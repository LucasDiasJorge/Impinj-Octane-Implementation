using System.Globalization;
using Microsoft.Data.Sqlite;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;
using Rfid.Platform.Host.Configuration;
using static Rfid.Platform.Host.Storage.SqliteDatabase;

namespace Rfid.Platform.Host.Storage;

public sealed record EventQuery
{
    public long After { get; init; }
    public int Limit { get; init; } = 100;
    public string? Type { get; init; }
    public string? Epc { get; init; }

    /// <summary>Mais novos primeiro. Sem isso a ordem é a do cursor.</summary>
    public bool Latest { get; init; }
}

/// <summary>Resumo das entregas de uma hora.</summary>
public sealed record DeliveryHour(DateTimeOffset Hour)
{
    public int Requests { get; init; }
    public int Failures { get; init; }
    public int Delivered { get; init; }
    public int Rejected { get; init; }

    /// <summary>Soma da espera de cada evento entre ser gerado e ser entregue.</summary>
    public double DelaySeconds { get; init; }
}

public sealed record RejectedDelivery(PlatformEvent Event, string? Error);

/// <summary>
/// Log de eventos, fila de saída, regras, insights e contadores por hora.
/// O evento e seu lugar na fila de saída são gravados na mesma transação,
/// então nenhum evento registrado fica sem ser entregue.
/// </summary>
public sealed class PlatformStore
{
    private const string LastAliveKey = "last-alive";
    internal const string PrunedBeforeKey = "pruned-before";

    private readonly SqliteDatabase _database;

    public PlatformStore(SqliteDatabase database)
    {
        _database = database;
    }

    public void Append(IReadOnlyCollection<PlatformEvent> events, Func<PlatformEvent, bool> shouldDeliver)
    {
        if (events.Count == 0)
        {
            return;
        }

        _database.Write((connection, transaction) =>
        {
            using SqliteCommand insertEvent = Command(connection, transaction, """
                INSERT INTO events (id, type, occurred_at, epc, zone, dwell, dwell_zone, flow, payload)
                VALUES ($id, $type, $occurredAt, $epc, $zone, $dwell, $dwellZone, $flow, $payload)
                RETURNING seq
                """);
            using SqliteCommand enqueue = Command(connection, transaction, "INSERT INTO outbox (seq) VALUES ($seq)");

            foreach (PlatformEvent platformEvent in events)
            {
                string? dwellZone = platformEvent.Type == EventTypes.TagMoved ? platformEvent.PreviousZone : platformEvent.Zone;

                insertEvent.Parameters.Clear();
                Bind(insertEvent, "$id", platformEvent.Id);
                Bind(insertEvent, "$type", platformEvent.Type);
                Bind(insertEvent, "$occurredAt", platformEvent.OccurredAt.ToUnixTimeMilliseconds());
                Bind(insertEvent, "$epc", platformEvent.Tag?.Epc);
                Bind(insertEvent, "$zone", platformEvent.Zone);
                Bind(insertEvent, "$dwell", platformEvent.DwellSeconds);
                Bind(insertEvent, "$dwellZone", platformEvent.DwellSeconds is null ? null : dwellZone);
                Bind(insertEvent, "$flow", platformEvent.Flow);
                Bind(insertEvent, "$payload", PlatformJson.Serialize(platformEvent));
                long sequence = (long)insertEvent.ExecuteScalar()!;

                if (shouldDeliver(platformEvent))
                {
                    enqueue.Parameters.Clear();
                    Bind(enqueue, "$seq", sequence);
                    enqueue.ExecuteNonQuery();
                }
            }
        });
    }

    public IReadOnlyList<PlatformEvent> QueryEvents(EventQuery query)
    {
        return _database.Read(
            $"""
            SELECT seq, payload FROM events
            WHERE seq > $after
              AND ($type IS NULL OR type = $type)
              AND ($epc IS NULL OR epc = $epc)
            ORDER BY seq {(query.Latest ? "DESC" : "ASC")}
            LIMIT $limit
            """,
            command =>
            {
                Bind(command, "$after", query.After);
                Bind(command, "$type", query.Type);
                Bind(command, "$epc", query.Epc);
                Bind(command, "$limit", query.Limit);
            },
            ReadEvent);
    }

    public IReadOnlyDictionary<string, int> CountByType(DateTimeOffset since)
    {
        return _database.Read(
            "SELECT type, COUNT(*) FROM events WHERE occurred_at >= $since GROUP BY type",
            command => Bind(command, "$since", since.ToUnixTimeMilliseconds()),
            reader => (Type: reader.GetString(0), Count: reader.GetInt32(1)))
            .ToDictionary(row => row.Type, row => row.Count);
    }

    public IReadOnlyDictionary<DateTimeOffset, int> HourlyEntries(DateTimeOffset from, DateTimeOffset until)
    {
        const long hour = 3_600_000;

        return _database.Read(
            """
            SELECT occurred_at / $hour, COUNT(*) FROM events
            WHERE type = $type AND occurred_at >= $from AND occurred_at < $until
            GROUP BY 1
            """,
            command =>
            {
                Bind(command, "$hour", hour);
                Bind(command, "$type", EventTypes.TagEntered);
                Bind(command, "$from", from.ToUnixTimeMilliseconds());
                Bind(command, "$until", until.ToUnixTimeMilliseconds());
            },
            reader => (Hour: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0) * hour), Count: reader.GetInt32(1)))
            .ToDictionary(row => row.Hour, row => row.Count);
    }

    public IReadOnlyList<(string Zone, double Seconds)> Dwells(DateTimeOffset since, int limit)
    {
        return _database.Read(
            """
            SELECT dwell_zone, dwell FROM events
            WHERE dwell_zone IS NOT NULL AND occurred_at >= $since
            ORDER BY seq DESC LIMIT $limit
            """,
            command =>
            {
                Bind(command, "$since", since.ToUnixTimeMilliseconds());
                Bind(command, "$limit", limit);
            },
            reader => (reader.GetString(0), reader.GetDouble(1)));
    }

    public IReadOnlyList<(string Name, int Count)> CountEntriesByZone(DateTimeOffset since)
    {
        return CountGrouped("zone", $"type IN ('{EventTypes.TagEntered}', '{EventTypes.TagMoved}')", since);
    }

    public IReadOnlyList<(string Name, int Count)> CountFlows(DateTimeOffset since)
    {
        return CountGrouped("flow", "flow IS NOT NULL", since);
    }

    /// <summary>Tags cujo último evento não foi uma saída, ou seja, que estavam presentes ao desligar.</summary>
    public IReadOnlyList<RestoredPresence> GetOpenPresences()
    {
        DateTimeOffset lastAlive = GetLastAlive();

        return _database.Read(
            """
            SELECT seq, payload FROM events
            WHERE seq IN (SELECT MAX(seq) FROM events WHERE epc IS NOT NULL GROUP BY epc)
              AND type <> $departed
            """,
            command => Bind(command, "$departed", EventTypes.TagDeparted),
            ReadEvent)
            .Select(last => new RestoredPresence(
                last.Tag!.Epc,
                last.Tid,
                last.Zone!,
                last.ReaderId!,
                last.Antenna ?? 0,
                last.EnteredAt ?? last.OccurredAt,
                last.OccurredAt,
                last.RecordedAt > lastAlive ? last.RecordedAt : lastAlive))
            .ToList();
    }

    /// <summary>
    /// Leitores que estavam conectados quando o processo parou, e até quando ele esteve vivo.
    /// </summary>
    public (IReadOnlyList<string> Readers, DateTimeOffset Until) GetReadersLeftOnline()
    {
        List<PlatformEvent> events = _database.Read(
            """
            SELECT seq, payload FROM events
            WHERE type IN ('reader.online', 'reader.offline') ORDER BY occurred_at, seq
            """,
            null,
            ReadEvent);

        List<PlatformEvent> last = events
            .GroupBy(entry => entry.ReaderId!, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .Where(entry => entry.Type == EventTypes.ReaderOnline)
            .ToList();
        DateTimeOffset lastAlive = GetLastAlive();
        DateTimeOffset until = last.Select(entry => entry.OccurredAt).Append(lastAlive).Max();
        return (last.Select(entry => entry.ReaderId!).ToList(), until);
    }

    /// <summary>Soma contadores novos aos que já existem para a mesma hora.</summary>
    public void AddUsage(IReadOnlyCollection<MeterReading> readings, IReadOnlyCollection<DeliveryHour> deliveries)
    {
        _database.Write((connection, transaction) =>
        {
            using SqliteCommand antennas = Command(connection, transaction, """
                INSERT INTO read_hours (hour, reader, antenna, reads, ignored, ghosts, sightings, rssi_sum, rssi_count)
                VALUES ($hour, $reader, $antenna, $reads, $ignored, $ghosts, $sightings, $rssiSum, $rssiCount)
                ON CONFLICT (hour, reader, antenna) DO UPDATE SET
                  reads = reads + excluded.reads, ignored = ignored + excluded.ignored,
                  ghosts = ghosts + excluded.ghosts, sightings = sightings + excluded.sightings,
                  rssi_sum = rssi_sum + excluded.rssi_sum, rssi_count = rssi_count + excluded.rssi_count
                """);
            using SqliteCommand rules = Command(connection, transaction, """
                INSERT INTO rule_hours (hour, rule_id, reads) VALUES ($hour, $rule, $reads)
                ON CONFLICT (hour, rule_id) DO UPDATE SET reads = reads + excluded.reads
                """);
            using SqliteCommand delivery = Command(connection, transaction, """
                INSERT INTO delivery_hours (hour, delivered, requests, failures, rejected, delay_sum)
                VALUES ($hour, $delivered, $requests, $failures, $rejected, $delay)
                ON CONFLICT (hour) DO UPDATE SET
                  delivered = delivered + excluded.delivered, requests = requests + excluded.requests,
                  failures = failures + excluded.failures, rejected = rejected + excluded.rejected,
                  delay_sum = delay_sum + excluded.delay_sum
                """);

            foreach (AntennaHour entry in readings.SelectMany(reading => reading.Antennas))
            {
                antennas.Parameters.Clear();
                Bind(antennas, "$hour", entry.Hour.ToUnixTimeMilliseconds());
                Bind(antennas, "$reader", entry.ReaderId);
                Bind(antennas, "$antenna", entry.Antenna);
                Bind(antennas, "$reads", entry.Reads);
                Bind(antennas, "$ignored", entry.Ignored);
                Bind(antennas, "$ghosts", entry.Ghosts);
                Bind(antennas, "$sightings", entry.Sightings);
                Bind(antennas, "$rssiSum", entry.RssiSum);
                Bind(antennas, "$rssiCount", entry.RssiCount);
                antennas.ExecuteNonQuery();
            }

            foreach (RuleHour entry in readings.SelectMany(reading => reading.Rules))
            {
                rules.Parameters.Clear();
                Bind(rules, "$hour", entry.Hour.ToUnixTimeMilliseconds());
                Bind(rules, "$rule", entry.RuleId);
                Bind(rules, "$reads", entry.Reads);
                rules.ExecuteNonQuery();
            }

            foreach (DeliveryHour entry in deliveries)
            {
                delivery.Parameters.Clear();
                Bind(delivery, "$hour", entry.Hour.ToUnixTimeMilliseconds());
                Bind(delivery, "$delivered", entry.Delivered);
                Bind(delivery, "$requests", entry.Requests);
                Bind(delivery, "$failures", entry.Failures);
                Bind(delivery, "$rejected", entry.Rejected);
                Bind(delivery, "$delay", entry.DelaySeconds);
                delivery.ExecuteNonQuery();
            }
        });
    }

    /// <summary>Marca que o processo estava vivo, para saber até quando as presenças abertas valem.</summary>
    public void SaveLastAlive(DateTimeOffset now)
    {
        _database.Execute(
            "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
            command =>
            {
                Bind(command, "$key", LastAliveKey);
                Bind(command, "$value", now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            });
    }

    public IReadOnlyList<IgnoreRule> GetRules()
    {
        return _database.Read("SELECT payload FROM rules ORDER BY id", null,
            reader => PlatformJson.Deserialize<IgnoreRule>(reader.GetString(0)));
    }

    public void SaveRule(IgnoreRule rule)
    {
        SaveDocument("rules", rule.Id, PlatformJson.Serialize(rule));
    }

    public bool DeleteRule(string id)
    {
        return _database.Execute("DELETE FROM rules WHERE id = $id", command => Bind(command, "$id", id)) > 0;
    }

    public IReadOnlyList<Insight> GetInsights()
    {
        return _database.Read("SELECT payload FROM insights", null,
            reader => PlatformJson.Deserialize<Insight>(reader.GetString(0)));
    }

    public void SaveInsight(Insight insight)
    {
        SaveDocument("insights", insight.Id, PlatformJson.Serialize(insight));
    }

    public IReadOnlyList<PlatformEvent> PeekOutbox(int limit)
    {
        return _database.Read(
            """
            SELECT e.seq, e.payload FROM outbox o JOIN events e ON e.seq = o.seq
            WHERE o.rejected = 0 ORDER BY o.seq LIMIT $limit
            """,
            command => Bind(command, "$limit", limit),
            ReadEvent);
    }

    public void RemoveFromOutbox(IEnumerable<long> sequences)
    {
        _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = Command(connection, transaction, "DELETE FROM outbox WHERE seq = $seq");

            foreach (long sequence in sequences)
            {
                command.Parameters.Clear();
                Bind(command, "$seq", sequence);
                command.ExecuteNonQuery();
            }
        });
    }

    public void MarkRejected(long sequence, string error)
    {
        _database.Execute("UPDATE outbox SET rejected = 1, error = $error WHERE seq = $seq", command =>
        {
            Bind(command, "$seq", sequence);
            Bind(command, "$error", error);
        });
    }

    public IReadOnlyList<RejectedDelivery> GetRejected(int limit)
    {
        return _database.Read(
            """
            SELECT e.seq, e.payload, o.error FROM outbox o JOIN events e ON e.seq = o.seq
            WHERE o.rejected = 1 ORDER BY o.seq DESC LIMIT $limit
            """,
            command => Bind(command, "$limit", limit),
            reader => new RejectedDelivery(ReadEvent(reader), reader.IsDBNull(2) ? null : reader.GetString(2)));
    }

    public int RetryRejected()
    {
        return _database.Execute("UPDATE outbox SET rejected = 0, error = NULL WHERE rejected = 1");
    }

    public int DiscardRejected()
    {
        return _database.Execute("DELETE FROM outbox WHERE rejected = 1");
    }

    public (int Pending, int Rejected, DateTimeOffset? OldestPendingAt) GetOutboxStatus()
    {
        return _database.Read(
            """
            SELECT
              (SELECT COUNT(*) FROM outbox WHERE rejected = 0),
              (SELECT COUNT(*) FROM outbox WHERE rejected = 1),
              (SELECT e.occurred_at FROM outbox o JOIN events e ON e.seq = o.seq WHERE o.rejected = 0 ORDER BY o.seq LIMIT 1)
            """,
            null,
            reader => (reader.GetInt32(0), reader.GetInt32(1),
                reader.IsDBNull(2) ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))))[0];
    }

    /// <summary>Descarta os mais antigos da fila de saída quando ela passa do teto.</summary>
    public int TrimOutbox(int maxPending)
    {
        return _database.Execute(
            """
            DELETE FROM outbox WHERE rejected = 0 AND seq <= (
              SELECT seq FROM outbox WHERE rejected = 0 ORDER BY seq DESC LIMIT 1 OFFSET $max)
            """,
            command => Bind(command, "$max", maxPending));
    }

    /// <summary>
    /// Apaga eventos antigos, menos os que ainda serão entregues, os que mantêm uma presença aberta
    /// e o último de cada leitor, que diz se ele está conectado.
    /// </summary>
    public int Prune(DateTimeOffset before)
    {
        foreach (string table in new[] { "read_hours", "rule_hours", "delivery_hours" })
        {
            _database.Execute($"DELETE FROM {table} WHERE hour < $before",
                command => Bind(command, "$before", before.ToUnixTimeMilliseconds()));
        }

        // Maior corte já feito: antes dele só restam eventos avulsos, preservados abaixo.
        _database.Execute(
            """
            INSERT INTO meta (key, value) VALUES ($key, $before)
            ON CONFLICT (key) DO UPDATE SET value = MAX(CAST(value AS INTEGER), CAST(excluded.value AS INTEGER))
            """,
            command =>
            {
                Bind(command, "$key", PrunedBeforeKey);
                Bind(command, "$before", before.ToUnixTimeMilliseconds());
            });

        return _database.Execute(
            """
            DELETE FROM events
            WHERE occurred_at < $before
              AND seq NOT IN (SELECT seq FROM outbox)
              AND seq NOT IN (
                SELECT MAX(seq) FROM events WHERE type IN ('reader.online', 'reader.offline') AND occurred_at < $before
                GROUP BY json_extract(payload, '$.readerId'))
              AND NOT (epc IS NOT NULL AND type <> $departed
                AND seq = (SELECT MAX(last.seq) FROM events last WHERE last.epc = events.epc))
            """,
            command =>
            {
                Bind(command, "$before", before.ToUnixTimeMilliseconds());
                Bind(command, "$departed", EventTypes.TagDeparted);
            });
    }

    private DateTimeOffset GetLastAlive()
    {
        string? value = _database.Read("SELECT value FROM meta WHERE key = $key",
            command => Bind(command, "$key", LastAliveKey),
            reader => reader.GetString(0)).FirstOrDefault();

        return value is null
            ? DateTimeOffset.MinValue
            : DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(value, CultureInfo.InvariantCulture));
    }

    private IReadOnlyList<(string Name, int Count)> CountGrouped(string column, string condition, DateTimeOffset since)
    {
        return _database.Read(
            $"""
            SELECT {column}, COUNT(*) FROM events
            WHERE occurred_at >= $since AND {condition}
            GROUP BY {column} ORDER BY 2 DESC
            """,
            command => Bind(command, "$since", since.ToUnixTimeMilliseconds()),
            reader => (reader.GetString(0), reader.GetInt32(1)));
    }

    private void SaveDocument(string table, string id, string payload)
    {
        _database.Execute(
            $"INSERT INTO {table} (id, payload) VALUES ($id, $payload) ON CONFLICT (id) DO UPDATE SET payload = excluded.payload",
            command =>
            {
                Bind(command, "$id", id);
                Bind(command, "$payload", payload);
            });
    }

    private static PlatformEvent ReadEvent(SqliteDataReader reader)
    {
        return PlatformJson.Deserialize<PlatformEvent>(reader.GetString(1)) with { Sequence = reader.GetInt64(0) };
    }
}

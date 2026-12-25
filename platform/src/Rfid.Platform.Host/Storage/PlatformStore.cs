using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Host.Configuration;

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

public sealed record RejectedDelivery(PlatformEvent Event, string? Error);

/// <summary>
/// Log de eventos, fila de saída, regras e insights em um arquivo SQLite.
/// O evento e seu lugar na fila de saída são gravados na mesma transação,
/// então nenhum evento registrado fica sem ser entregue.
/// </summary>
public sealed class PlatformStore
{
    private const string LastAliveKey = "last-alive";

    private readonly string _connectionString;

    /// <summary>O SQLite aceita um escritor por vez; o lock evita esperar pelo busy timeout.</summary>
    private readonly Lock _writeGate = new();

    public PlatformStore(IOptions<PlatformOptions> options, IHostEnvironment environment)
    {
        string path = Path.GetFullPath(options.Value.Storage.Path, environment.ContentRootPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        _connectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        CreateSchema();
    }

    public void Append(IReadOnlyCollection<PlatformEvent> events, Func<PlatformEvent, bool> shouldDeliver)
    {
        if (events.Count == 0)
        {
            return;
        }

        Write((connection, transaction) =>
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
        return Read(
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
        return Read(
            "SELECT type, COUNT(*) FROM events WHERE occurred_at >= $since GROUP BY type",
            command => Bind(command, "$since", since.ToUnixTimeMilliseconds()),
            reader => (Type: reader.GetString(0), Count: reader.GetInt32(1)))
            .ToDictionary(row => row.Type, row => row.Count);
    }

    public IReadOnlyDictionary<DateTimeOffset, int> HourlyEntries(DateTimeOffset from, DateTimeOffset until)
    {
        const long hour = 3_600_000;

        return Read(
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
        return Read(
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

        return Read(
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

    /// <summary>Marca que o processo estava vivo, para saber até quando as presenças abertas valem.</summary>
    public void SaveLastAlive(DateTimeOffset now)
    {
        Execute(
            "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
            command =>
            {
                Bind(command, "$key", LastAliveKey);
                Bind(command, "$value", now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            });
    }

    public IReadOnlyList<IgnoreRule> GetRules()
    {
        return Read("SELECT payload FROM rules ORDER BY id", _ => { },
            reader => PlatformJson.Deserialize<IgnoreRule>(reader.GetString(0)));
    }

    public void SaveRule(IgnoreRule rule)
    {
        SaveDocument("rules", rule.Id, PlatformJson.Serialize(rule));
    }

    public bool DeleteRule(string id)
    {
        return Execute("DELETE FROM rules WHERE id = $id", command => Bind(command, "$id", id)) > 0;
    }

    public IReadOnlyList<Insight> GetInsights()
    {
        return Read("SELECT payload FROM insights", _ => { },
            reader => PlatformJson.Deserialize<Insight>(reader.GetString(0)));
    }

    public void SaveInsight(Insight insight)
    {
        SaveDocument("insights", insight.Id, PlatformJson.Serialize(insight));
    }

    public IReadOnlyList<PlatformEvent> PeekOutbox(int limit)
    {
        return Read(
            """
            SELECT e.seq, e.payload FROM outbox o JOIN events e ON e.seq = o.seq
            WHERE o.rejected = 0 ORDER BY o.seq LIMIT $limit
            """,
            command => Bind(command, "$limit", limit),
            ReadEvent);
    }

    public void MarkDelivered(IEnumerable<long> sequences)
    {
        Write((connection, transaction) =>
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
        Execute("UPDATE outbox SET rejected = 1, error = $error WHERE seq = $seq", command =>
        {
            Bind(command, "$seq", sequence);
            Bind(command, "$error", error);
        });
    }

    public IReadOnlyList<RejectedDelivery> GetRejected(int limit)
    {
        return Read(
            """
            SELECT e.seq, e.payload, o.error FROM outbox o JOIN events e ON e.seq = o.seq
            WHERE o.rejected = 1 ORDER BY o.seq DESC LIMIT $limit
            """,
            command => Bind(command, "$limit", limit),
            reader => new RejectedDelivery(ReadEvent(reader), reader.IsDBNull(2) ? null : reader.GetString(2)));
    }

    public int RetryRejected()
    {
        return Execute("UPDATE outbox SET rejected = 0, error = NULL WHERE rejected = 1", _ => { });
    }

    public int DiscardRejected()
    {
        return Execute("DELETE FROM outbox WHERE rejected = 1", _ => { });
    }

    public (int Pending, int Rejected, DateTimeOffset? OldestPendingAt) GetOutboxStatus()
    {
        return Read(
            """
            SELECT
              (SELECT COUNT(*) FROM outbox WHERE rejected = 0),
              (SELECT COUNT(*) FROM outbox WHERE rejected = 1),
              (SELECT e.occurred_at FROM outbox o JOIN events e ON e.seq = o.seq WHERE o.rejected = 0 ORDER BY o.seq LIMIT 1)
            """,
            _ => { },
            reader => (reader.GetInt32(0), reader.GetInt32(1),
                reader.IsDBNull(2) ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))))[0];
    }

    /// <summary>Descarta os mais antigos da fila de saída quando ela passa do teto.</summary>
    public int TrimOutbox(int maxPending)
    {
        return Execute(
            """
            DELETE FROM outbox WHERE rejected = 0 AND seq <= (
              SELECT seq FROM outbox WHERE rejected = 0 ORDER BY seq DESC LIMIT 1 OFFSET $max)
            """,
            command => Bind(command, "$max", maxPending));
    }

    /// <summary>
    /// Apaga eventos antigos, menos os que ainda serão entregues e os que mantêm uma presença aberta.
    /// </summary>
    public int Prune(DateTimeOffset before)
    {
        return Execute(
            """
            DELETE FROM events
            WHERE occurred_at < $before
              AND seq NOT IN (SELECT seq FROM outbox)
              AND NOT (epc IS NOT NULL AND type <> $departed
                AND seq = (SELECT MAX(last.seq) FROM events last WHERE last.epc = events.epc))
            """,
            command =>
            {
                Bind(command, "$before", before.ToUnixTimeMilliseconds());
                Bind(command, "$departed", EventTypes.TagDeparted);
            });
    }

    private void CreateSchema()
    {
        Execute(
            """
            PRAGMA journal_mode = WAL;

            CREATE TABLE IF NOT EXISTS events (
              seq INTEGER PRIMARY KEY AUTOINCREMENT,
              id TEXT NOT NULL,
              type TEXT NOT NULL,
              occurred_at INTEGER NOT NULL,
              epc TEXT,
              zone TEXT,
              dwell REAL,
              dwell_zone TEXT,
              flow TEXT,
              payload TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_events_time ON events (occurred_at, type);
            CREATE INDEX IF NOT EXISTS ix_events_epc ON events (epc, seq) WHERE epc IS NOT NULL;

            CREATE TABLE IF NOT EXISTS outbox (
              seq INTEGER PRIMARY KEY,
              rejected INTEGER NOT NULL DEFAULT 0,
              error TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_outbox_rejected ON outbox (rejected, seq);

            CREATE TABLE IF NOT EXISTS rules (id TEXT PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS insights (id TEXT PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """,
            _ => { });
    }

    private DateTimeOffset GetLastAlive()
    {
        string? value = Read("SELECT value FROM meta WHERE key = $key",
            command => Bind(command, "$key", LastAliveKey),
            reader => reader.GetString(0)).FirstOrDefault();

        return value is null
            ? DateTimeOffset.MinValue
            : DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(value, CultureInfo.InvariantCulture));
    }

    private IReadOnlyList<(string Name, int Count)> CountGrouped(string column, string condition, DateTimeOffset since)
    {
        return Read(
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
        Execute(
            $"INSERT INTO {table} (id, payload) VALUES ($id, $payload) ON CONFLICT (id) DO UPDATE SET payload = excluded.payload",
            command =>
            {
                Bind(command, "$id", id);
                Bind(command, "$payload", payload);
            });
    }

    private int Execute(string sql, Action<SqliteCommand> bind)
    {
        lock (_writeGate)
        {
            using SqliteConnection connection = Open();
            using SqliteCommand command = Command(connection, null, sql);
            bind(command);
            return command.ExecuteNonQuery();
        }
    }

    private void Write(Action<SqliteConnection, SqliteTransaction> work)
    {
        lock (_writeGate)
        {
            using SqliteConnection connection = Open();
            using SqliteTransaction transaction = connection.BeginTransaction();
            work(connection, transaction);
            transaction.Commit();
        }
    }

    private List<T> Read<T>(string sql, Action<SqliteCommand> bind, Func<SqliteDataReader, T> map)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, null, sql);
        bind(command);

        using SqliteDataReader reader = command.ExecuteReader();
        List<T> rows = [];

        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    private SqliteConnection Open()
    {
        SqliteConnection connection = new(_connectionString);
        connection.Open();

        // Em WAL, NORMAL não corrompe o banco em queda de energia e poupa a memória flash do leitor.
        using SqliteCommand pragma = Command(connection, null, "PRAGMA synchronous = NORMAL");
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Bind(SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static PlatformEvent ReadEvent(SqliteDataReader reader)
    {
        return PlatformJson.Deserialize<PlatformEvent>(reader.GetString(1)) with { Sequence = reader.GetInt64(0) };
    }
}

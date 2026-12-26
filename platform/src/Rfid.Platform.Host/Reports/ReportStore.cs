using Microsoft.Data.Sqlite;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Stats;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Storage;
using static Rfid.Platform.Host.Storage.SqliteDatabase;

namespace Rfid.Platform.Host.Reports;

public sealed record EpcCount(string Epc, int Entries, DateTimeOffset LastSeen);

public sealed record DwellSample(string Epc, string Zone, double Seconds, DateTimeOffset EndedAt);

/// <summary>Consultas dos relatórios sobre o log de eventos e os contadores por hora.</summary>
public sealed class ReportStore
{
    private const string InPeriod = "occurred_at >= $from AND occurred_at < $to";

    private readonly SqliteDatabase _database;

    public ReportStore(SqliteDatabase database)
    {
        _database = database;
    }

    /// <summary>De quando em diante o histórico está completo; nulo se ainda não há eventos.</summary>
    public DateTimeOffset? GetHistoryStart()
    {
        return _database.Read<DateTimeOffset?>(
            """
            SELECT MAX(
              (SELECT MIN(occurred_at) FROM events),
              COALESCE((SELECT CAST(value AS INTEGER) FROM meta WHERE key = $key), 0))
            """,
            command => Bind(command, "$key", PlatformStore.PrunedBeforeKey),
            reader => reader.IsDBNull(0) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)))[0];
    }

    public IReadOnlyList<(DateTimeOffset Bucket, string Type, int Count)> CountTagEvents(ReportPeriod period)
    {
        return _database.Read(
            $"""
            SELECT {BucketOf("occurred_at")}, type, COUNT(*) FROM events
            WHERE {InPeriod} AND epc IS NOT NULL AND {IsRealTransition}
            GROUP BY 1, 2
            """,
            command => BindBuckets(command, period),
            reader => (ToBucket(reader.GetInt64(0), period), reader.GetString(1), reader.GetInt32(2)));
    }

    public int CountDistinctTags(ReportPeriod period)
    {
        return _database.Read(
            $"SELECT COUNT(DISTINCT epc) FROM events WHERE {InPeriod}",
            command => BindPeriod(command, period),
            reader => reader.GetInt32(0))[0];
    }

    /// <summary>Chegadas e saídas por zona. Mudar de zona é sair de uma e chegar em outra.</summary>
    public IReadOnlyList<ZoneMovement> CountByZone(ReportPeriod period)
    {
        return _database.Read(
            $"""
            SELECT zone, SUM(arrival), SUM(1 - arrival), COUNT(DISTINCT epc) FROM (
              SELECT zone, epc, 1 AS arrival FROM events
              WHERE {InPeriod} AND type IN ('tag.entered', 'tag.moved') AND {IsRealTransition}
              UNION ALL
              SELECT dwell_zone, epc, 0 FROM events
              WHERE {InPeriod} AND type IN ('tag.departed', 'tag.moved') AND dwell_zone IS NOT NULL
            ) GROUP BY zone ORDER BY 2 DESC, zone
            """,
            command => BindPeriod(command, period),
            reader => new ZoneMovement(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3)));
    }

    public IReadOnlyList<(string Flow, DateTimeOffset Bucket, int Count)> CountFlows(ReportPeriod period)
    {
        return _database.Read(
            $"SELECT flow, {BucketOf("occurred_at")}, COUNT(*) FROM events WHERE {InPeriod} AND flow IS NOT NULL GROUP BY 1, 2",
            command => BindBuckets(command, period),
            reader => (reader.GetString(0), ToBucket(reader.GetInt64(1), period), reader.GetInt32(2)));
    }

    public IReadOnlyDictionary<string, int> CountDistinctTagsByFlow(ReportPeriod period)
    {
        return _database.Read(
            $"SELECT flow, COUNT(DISTINCT epc) FROM events WHERE {InPeriod} AND flow IS NOT NULL GROUP BY flow",
            command => BindPeriod(command, period),
            reader => (Flow: reader.GetString(0), Count: reader.GetInt32(1)))
            .ToDictionary(row => row.Flow, row => row.Count);
    }

    /// <summary>Permanências encerradas no período, agrupadas por zona e já ordenadas.</summary>
    public IReadOnlyList<(string Zone, double Seconds)> GetDwells(ReportPeriod period)
    {
        return _database.Read(
            $"SELECT dwell_zone, dwell FROM events WHERE {InPeriod} AND dwell_zone IS NOT NULL ORDER BY dwell_zone, dwell",
            command => BindPeriod(command, period),
            reader => (reader.GetString(0), reader.GetDouble(1)));
    }

    public IReadOnlyList<DwellSample> GetLongestDwells(ReportPeriod period, int limit)
    {
        return _database.Read(
            $"""
            SELECT epc, dwell_zone, dwell, occurred_at FROM events
            WHERE {InPeriod} AND dwell_zone IS NOT NULL ORDER BY dwell DESC LIMIT $limit
            """,
            command =>
            {
                BindPeriod(command, period);
                Bind(command, "$limit", limit);
            },
            reader => new DwellSample(reader.GetString(0), reader.GetString(1), reader.GetDouble(2), ToInstant(reader.GetInt64(3))));
    }

    public IReadOnlyList<EpcCount> CountEntriesByEpc(ReportPeriod period)
    {
        return _database.Read(
            $"SELECT epc, COUNT(*), MAX(occurred_at) FROM events WHERE {InPeriod} AND type = 'tag.entered' GROUP BY epc",
            command => BindPeriod(command, period),
            reader => new EpcCount(reader.GetString(0), reader.GetInt32(1), ToInstant(reader.GetInt64(2))));
    }

    /// <summary>Entradas por hora cheia, no fuso do período.</summary>
    public IReadOnlyList<(DateTimeOffset Hour, int Count)> CountEntriesByHour(ReportPeriod period)
    {
        return _database.Read(
            $"SELECT {BucketOf("occurred_at")}, COUNT(*) FROM events WHERE {InPeriod} AND type = 'tag.entered' GROUP BY 1",
            command =>
            {
                BindPeriod(command, period);
                Bind(command, "$offset", (long)period.Offset.TotalMilliseconds);
                Bind(command, "$width", (long)TimeSpan.FromHours(1).TotalMilliseconds);
            },
            reader => (new DateTimeOffset(
                DateTimeOffset.UnixEpoch.Ticks + (reader.GetInt64(0) * TimeSpan.TicksPerHour), period.Offset), reader.GetInt32(1)));
    }

    /// <summary>Conexões e quedas do período, mais a última anterior a ele, que dá o estado inicial.</summary>
    public IReadOnlyList<PlatformEvent> GetReaderEvents(ReportPeriod period)
    {
        return _database.Read(
            """
            SELECT payload FROM events
            WHERE type IN ('reader.online', 'reader.offline') AND occurred_at < $to
              AND (occurred_at >= $from OR seq IN (
                SELECT MAX(seq) FROM events
                WHERE type IN ('reader.online', 'reader.offline') AND occurred_at < $from
                GROUP BY json_extract(payload, '$.readerId')))
            ORDER BY occurred_at, seq
            """,
            command => BindPeriod(command, period),
            ReadPayload);
    }

    public IReadOnlyList<PlatformEvent> GetInsightEvents(ReportPeriod period)
    {
        return _database.Read(
            $"SELECT payload FROM events WHERE {InPeriod} AND type = 'insight.raised' ORDER BY seq DESC",
            command => BindPeriod(command, period),
            ReadPayload);
    }

    public IReadOnlyList<AntennaHour> GetAntennaHours(ReportPeriod period)
    {
        return _database.Read(
            """
            SELECT hour, reader, antenna, reads, ignored, ghosts, sightings, rssi_sum, rssi_count
            FROM read_hours WHERE hour >= $from AND hour < $to
            """,
            command => BindHours(command, period),
            reader => new AntennaHour
            {
                Hour = ToInstant(reader.GetInt64(0)),
                ReaderId = reader.GetString(1),
                Antenna = reader.GetInt32(2),
                Reads = reader.GetInt32(3),
                Ignored = reader.GetInt32(4),
                Ghosts = reader.GetInt32(5),
                Sightings = reader.GetInt32(6),
                RssiSum = reader.GetDouble(7),
                RssiCount = reader.GetInt32(8)
            });
    }

    public IReadOnlyDictionary<string, long> CountReadsByRule(ReportPeriod period)
    {
        return _database.Read(
            "SELECT rule_id, SUM(reads) FROM rule_hours WHERE hour >= $from AND hour < $to GROUP BY rule_id",
            command => BindHours(command, period),
            reader => (Rule: reader.GetString(0), Reads: reader.GetInt64(1)))
            .ToDictionary(row => row.Rule, row => row.Reads);
    }

    public IReadOnlyList<DeliveryHour> GetDeliveryHours(ReportPeriod period)
    {
        return _database.Read(
            """
            SELECT hour, delivered, requests, failures, rejected, delay_sum
            FROM delivery_hours WHERE hour >= $from AND hour < $to
            """,
            command => BindHours(command, period),
            reader => new DeliveryHour(ToInstant(reader.GetInt64(0)))
            {
                Delivered = reader.GetInt32(1),
                Requests = reader.GetInt32(2),
                Failures = reader.GetInt32(3),
                Rejected = reader.GetInt32(4),
                DelaySeconds = reader.GetDouble(5)
            });
    }

    /// <summary>
    /// Mudança de zona sem permanência é uma zona renomeada nas configurações: a tag não se mexeu.
    /// </summary>
    private const string IsRealTransition = "NOT (type = 'tag.moved' AND dwell IS NULL)";

    private static string BucketOf(string column)
    {
        return $"({column} + $offset) / $width";
    }

    private static DateTimeOffset ToBucket(long index, ReportPeriod period)
    {
        return new DateTimeOffset(DateTimeOffset.UnixEpoch.Ticks + (index * period.BucketWidth.Ticks), period.Offset);
    }

    private static DateTimeOffset ToInstant(long milliseconds)
    {
        return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
    }

    private static void BindPeriod(SqliteCommand command, ReportPeriod period)
    {
        Bind(command, "$from", period.From.ToUnixTimeMilliseconds());
        Bind(command, "$to", period.To.ToUnixTimeMilliseconds());
    }

    private static void BindBuckets(SqliteCommand command, ReportPeriod period)
    {
        BindPeriod(command, period);
        Bind(command, "$offset", (long)period.Offset.TotalMilliseconds);
        Bind(command, "$width", (long)period.BucketWidth.TotalMilliseconds);
    }

    /// <summary>Os contadores são por hora cheia: a hora em que o período começa entra inteira.</summary>
    private static void BindHours(SqliteCommand command, ReportPeriod period)
    {
        long from = period.From.ToUnixTimeMilliseconds();
        Bind(command, "$from", from - (from % (long)TimeSpan.FromHours(1).TotalMilliseconds));
        Bind(command, "$to", period.To.ToUnixTimeMilliseconds());
    }

    private static PlatformEvent ReadPayload(SqliteDataReader reader)
    {
        return PlatformJson.Deserialize<PlatformEvent>(reader.GetString(0));
    }
}

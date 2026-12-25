using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;

namespace Rfid.Platform.Host.Reports;

/// <summary>
/// Intervalo de um relatório. <see cref="Offset"/> é o fuso de quem está vendo: dias e horas do
/// dia são dele, não do servidor. É um valor fixo, então numa virada de horário de verão dentro
/// do período os dias de um dos lados ficam deslocados em uma hora.
/// </summary>
public sealed record ReportPeriod(DateTimeOffset From, DateTimeOffset To, TimeSpan Offset)
{
    private static readonly TimeSpan HourlyLimit = TimeSpan.FromHours(48);

    public TimeSpan Length => To - From;
    public TimeSpan BucketWidth => Length <= HourlyLimit ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
    public ReportPeriod Previous => new(From - Length, From, Offset);

    /// <summary>Início de cada intervalo, no fuso de quem está vendo, inclusive dos vazios.</summary>
    public IEnumerable<DateTimeOffset> Buckets
    {
        get
        {
            for (DateTimeOffset bucket = BucketOf(From); bucket < To; bucket += BucketWidth)
            {
                yield return bucket;
            }
        }
    }

    public DateTimeOffset BucketOf(DateTimeOffset at)
    {
        long local = at.UtcTicks + Offset.Ticks;
        return new DateTimeOffset(local - (local % BucketWidth.Ticks), Offset);
    }
}

/// <param name="HistoryStart">
/// De quando em diante o histórico está completo. Uma comparação que começa antes está incompleta.
/// </param>
public sealed record ReportHeader(DateTimeOffset From, DateTimeOffset To, string Bucket, DateTimeOffset? HistoryStart);

public sealed record MovementTotals(int Entries, int Moves, int Exits, int DistinctTags);

public sealed record MovementPoint(DateTimeOffset At, int Entries, int Moves, int Exits);

public sealed record ZoneMovement(string Zone, int Arrivals, int Exits, int DistinctTags);

public sealed record MovementReport(
    ReportHeader Period,
    MovementTotals Totals,
    MovementTotals Previous,
    IReadOnlyList<MovementPoint> Points,
    IReadOnlyList<ZoneMovement> Zones);

public sealed record CountPoint(DateTimeOffset At, int Count);

public sealed record FlowSummary(string Flow, int Total, int Previous, int DistinctTags, IReadOnlyList<CountPoint> Points);

public sealed record FlowReport(ReportHeader Period, IReadOnlyList<FlowSummary> Flows);

/// <param name="Histogram">Quantas permanências caem em cada faixa de <see cref="DwellReport.Bounds"/>.</param>
public sealed record ZoneDwell(
    string Zone, int Count, double MedianSeconds, double P90Seconds, double MaxSeconds, IReadOnlyList<int> Histogram);

public sealed record LongDwell(string Epc, string? Gtin, string Zone, double Seconds, DateTimeOffset EndedAt);

/// <param name="Bounds">Limite superior de cada faixa, em segundos. A última faixa não tem limite.</param>
public sealed record DwellReport(
    ReportHeader Period, IReadOnlyList<double> Bounds, IReadOnlyList<ZoneDwell> Zones, IReadOnlyList<LongDwell> Longest);

public sealed record ProductSummary(
    string? Gtin, string? CompanyPrefix, string Scheme, int Entries, int DistinctTags, int Present, DateTimeOffset LastSeen);

public sealed record CompanySummary(string? CompanyPrefix, int Entries, int DistinctTags);

public sealed record ProductReport(
    ReportHeader Period, int TotalProducts, IReadOnlyList<ProductSummary> Products, IReadOnlyList<CompanySummary> Companies);

/// <param name="Weekday">0 é domingo.</param>
/// <param name="Average">Entradas em média por ocorrência desse dia da semana no período.</param>
public sealed record HourCell(int Weekday, int Hour, int Entries, double Average);

public sealed record PeakReport(ReportHeader Period, int Entries, IReadOnlyList<int> Occurrences, IReadOnlyList<HourCell> Cells);

public sealed record Outage(string ReaderId, DateTimeOffset Start, DateTimeOffset? End, double Seconds, string? Reason);

public sealed record ReaderUptime(
    string ReaderId, double? Availability, double KnownSeconds, double DownSeconds, int Outages, double LongestOutageSeconds);

public sealed record AntennaUsage(
    string ReaderId,
    int Antenna,
    string Zone,
    long Reads,
    long Ignored,
    int Sightings,
    int Ghosts,
    double? MeanRssiDbm,
    IReadOnlyList<long> Trend);

public sealed record ReaderReport(
    ReportHeader Period,
    IReadOnlyList<ReaderUptime> Readers,
    IReadOnlyList<Outage> Outages,
    IReadOnlyList<AntennaUsage> Antennas);

public sealed record FilterPoint(DateTimeOffset At, long Accepted, long Ignored);

public sealed record RuleUsage(string RuleId, string? Name, RuleAction? Action, RuleMode? Mode, bool Enabled, long Reads);

public sealed record FilterReport(
    ReportHeader Period, long Reads, long Ignored, double PreviousIgnoredShare,
    IReadOnlyList<FilterPoint> Points, IReadOnlyList<RuleUsage> Rules);

public sealed record DeliveryPoint(DateTimeOffset At, int Delivered, int Requests, int Failures, int Rejected, double? MeanDelaySeconds);

public sealed record DeliveryReport(
    ReportHeader Period, int Delivered, int Requests, int Failures, int Rejected, double? MeanDelaySeconds,
    IReadOnlyList<DeliveryPoint> Points);

public sealed record KindSummary(string Kind, InsightSeverity Severity, int Count, DateTimeOffset LastAt);

/// <param name="Status">Situação atual; nula quando o insight já foi esquecido.</param>
public sealed record Occurrence(
    DateTimeOffset At, string Kind, InsightSeverity Severity, string Title, string Message, InsightStatus? Status);

public sealed record InsightReport(
    ReportHeader Period, int Total, int PreviousTotal, IReadOnlyList<KindSummary> Kinds,
    IReadOnlyList<CountPoint> Points, IReadOnlyList<Occurrence> Occurrences);

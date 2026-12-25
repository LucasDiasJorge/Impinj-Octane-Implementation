using Rfid.Platform.Core;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Reports;

/// <summary>Monta os relatórios de um período, com a comparação com o período anterior.</summary>
public sealed class ReportService
{
    private const int MaxProducts = 500;
    private const int MaxLongDwells = 50;
    private const int MaxOccurrences = 500;
    private const int MaxOutages = 500;

    /// <summary>Trocar a configuração reconecta o leitor em um instante, e isso não é queda.</summary>
    private const double MinOutageSeconds = 1;

    /// <summary>1, 5, 15 minutos, 1, 4 e 24 horas.</summary>
    private static readonly double[] DwellBounds = [60, 300, 900, 3_600, 14_400, 86_400];

    private readonly ReportStore _reports;
    private readonly PlatformStore _store;
    private readonly PlatformEngine _engine;
    private readonly UsageRecorder _usage;
    private readonly LiveOptions _options;

    public ReportService(ReportStore reports, PlatformStore store, PlatformEngine engine, UsageRecorder usage, LiveOptions options)
    {
        _reports = reports;
        _store = store;
        _engine = engine;
        _usage = usage;
        _options = options;
    }

    public MovementReport Movement(ReportPeriod period)
    {
        ILookup<DateTimeOffset, (DateTimeOffset Bucket, string Type, int Count)> byBucket =
            _reports.CountTagEvents(period).ToLookup(row => row.Bucket);

        List<MovementPoint> points = period.Buckets
            .Select(bucket =>
            {
                (int entries, int moves, int exits) = Sum(byBucket[bucket]);
                return new MovementPoint(bucket, entries, moves, exits);
            })
            .ToList();

        return new MovementReport(
            Header(period), MovementTotals(period), MovementTotals(period.Previous), points, _reports.CountByZone(period));
    }

    public FlowReport Flows(ReportPeriod period)
    {
        ILookup<string, (string Flow, DateTimeOffset Bucket, int Count)> current = _reports.CountFlows(period).ToLookup(row => row.Flow);
        ILookup<string, (string Flow, DateTimeOffset Bucket, int Count)> previous =
            _reports.CountFlows(period.Previous).ToLookup(row => row.Flow);
        IReadOnlyDictionary<string, int> distinct = _reports.CountDistinctTagsByFlow(period);

        // Os configurados aparecem mesmo zerados; os que saíram da configuração, só se tiverem histórico.
        List<FlowSummary> flows = _options.Current.Flows.Select(flow => flow.Name)
            .Union(current.Select(group => group.Key).Order())
            .Select(name =>
            {
                Dictionary<DateTimeOffset, int> counts = current[name].ToDictionary(row => row.Bucket, row => row.Count);
                return new FlowSummary(
                    name,
                    counts.Values.Sum(),
                    previous[name].Sum(row => row.Count),
                    distinct.GetValueOrDefault(name),
                    period.Buckets.Select(bucket => new CountPoint(bucket, counts.GetValueOrDefault(bucket))).ToList());
            })
            .ToList();

        return new FlowReport(Header(period), flows);
    }

    public DwellReport Dwell(ReportPeriod period)
    {
        List<ZoneDwell> zones = _reports.GetDwells(period)
            .GroupBy(dwell => dwell.Zone, dwell => dwell.Seconds)
            .Select(group =>
            {
                List<double> sorted = group.ToList();
                int[] histogram = new int[DwellBounds.Length + 1];

                foreach (double seconds in sorted)
                {
                    histogram[DwellBounds.Count(bound => seconds >= bound)]++;
                }

                return new ZoneDwell(
                    group.Key, sorted.Count, Percentile(sorted, 0.5), Percentile(sorted, 0.9), sorted[^1], histogram);
            })
            .OrderByDescending(zone => zone.Count)
            .ToList();

        List<LongDwell> longest = _reports.GetLongestDwells(period, MaxLongDwells)
            .Select(sample => new LongDwell(
                sample.Epc, EpcDecoder.Decode(sample.Epc).Gtin, sample.Zone, sample.Seconds, sample.EndedAt))
            .ToList();

        return new DwellReport(Header(period), DwellBounds, zones, longest);
    }

    public ProductReport Products(ReportPeriod period)
    {
        ILookup<ProductKey, TagView> present = _engine.GetPresentTags().ToLookup(tag => KeyOf(tag.Identity));
        List<(ProductKey Key, EpcCount Tag)> tags = _reports.CountEntriesByEpc(period)
            .Select(tag => (KeyOf(EpcDecoder.Decode(tag.Epc)), tag))
            .ToList();

        List<ProductSummary> products = tags
            .GroupBy(entry => entry.Key, entry => entry.Tag)
            .Select(group => new ProductSummary(
                group.Key.Gtin,
                group.Key.CompanyPrefix,
                group.Key.Scheme,
                group.Sum(tag => tag.Entries),
                group.Count(),
                present[group.Key].Count(),
                group.Max(tag => tag.LastSeen)))
            .OrderByDescending(product => product.DistinctTags)
            .ThenBy(product => product.Gtin, StringComparer.Ordinal)
            .ToList();

        List<CompanySummary> companies = tags
            .GroupBy(entry => entry.Key.CompanyPrefix, entry => entry.Tag)
            .Select(group => new CompanySummary(group.Key, group.Sum(tag => tag.Entries), group.Count()))
            .OrderByDescending(company => company.DistinctTags)
            .ToList();

        return new ProductReport(Header(period), products.Count, products.Take(MaxProducts).ToList(), companies);
    }

    public PeakReport Peaks(ReportPeriod period)
    {
        IReadOnlyList<(DateTimeOffset Hour, int Count)> hours = _reports.CountEntriesByHour(period);
        ILookup<(int, int), int> counts = hours.ToLookup(row => ((int)row.Hour.DayOfWeek, row.Hour.Hour), row => row.Count);

        // Quantas vezes cada dia da semana aparece no período, para a média não favorecer os repetidos.
        int[] occurrences = new int[7];
        DateTime lastDay = period.To.ToOffset(period.Offset).AddTicks(-1).Date;

        for (DateTime day = period.From.ToOffset(period.Offset).Date; day <= lastDay; day = day.AddDays(1))
        {
            occurrences[(int)day.DayOfWeek]++;
        }

        List<HourCell> cells =
        [
            .. from weekday in Enumerable.Range(0, 7)
               from hour in Enumerable.Range(0, 24)
               let entries = counts[(weekday, hour)].Sum()
               select new HourCell(weekday, hour, entries, occurrences[weekday] == 0 ? 0 : (double)entries / occurrences[weekday])
        ];

        return new PeakReport(Header(period), hours.Sum(row => row.Count), occurrences, cells);
    }

    public ReaderReport Readers(ReportPeriod period, DateTimeOffset now)
    {
        _usage.Flush();

        ILookup<string, PlatformEvent> events = _reports.GetReaderEvents(period)
            .ToLookup(entry => entry.ReaderId!, StringComparer.OrdinalIgnoreCase);
        DateTimeOffset end = period.To < now ? period.To : now;

        List<(ReaderUptime Uptime, List<Outage> Outages)> readers = events.Select(group => group.Key)
            .Union(_options.Current.Readers.Keys, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(reader => MeasureUptime(reader, events[reader].ToList(), period.From, end))
            .Where(reader => reader.Uptime.KnownSeconds > 0 || _options.Current.Readers.ContainsKey(reader.Uptime.ReaderId))
            .ToList();

        return new ReaderReport(
            Header(period),
            readers.Select(reader => reader.Uptime).ToList(),
            readers.SelectMany(reader => reader.Outages).OrderByDescending(outage => outage.Start).Take(MaxOutages).ToList(),
            SummarizeAntennas(period));
    }

    public FilterReport Filter(ReportPeriod period)
    {
        _usage.Flush();

        IReadOnlyList<AntennaHour> hours = _reports.GetAntennaHours(period);
        ILookup<DateTimeOffset, AntennaHour> byBucket = hours.ToLookup(hour => period.BucketOf(hour.Hour));
        IReadOnlyList<AntennaHour> previous = _reports.GetAntennaHours(period.Previous);
        IReadOnlyDictionary<string, long> usage = _reports.CountReadsByRule(period);
        Dictionary<string, IgnoreRule> rules = _store.GetRules().ToDictionary(rule => rule.Id);

        List<FilterPoint> points = period.Buckets
            .Select(bucket =>
            {
                long ignored = byBucket[bucket].Sum(hour => (long)hour.Ignored);
                return new FilterPoint(bucket, byBucket[bucket].Sum(hour => (long)hour.Reads) - ignored, ignored);
            })
            .ToList();

        List<RuleUsage> byRule = rules.Keys.Union(usage.Keys)
            .Select(id =>
            {
                IgnoreRule? rule = rules.GetValueOrDefault(id);
                return new RuleUsage(id, rule?.Name, rule?.Action, rule?.Mode, rule?.Enabled ?? false, usage.GetValueOrDefault(id));
            })
            .OrderByDescending(rule => rule.Reads)
            .ToList();

        long previousReads = previous.Sum(hour => (long)hour.Reads);

        return new FilterReport(
            Header(period),
            hours.Sum(hour => (long)hour.Reads),
            hours.Sum(hour => (long)hour.Ignored),
            previousReads == 0 ? 0 : (double)previous.Sum(hour => (long)hour.Ignored) / previousReads,
            points,
            byRule);
    }

    public DeliveryReport Delivery(ReportPeriod period)
    {
        _usage.Flush();

        IReadOnlyList<DeliveryHour> hours = _reports.GetDeliveryHours(period);
        ILookup<DateTimeOffset, DeliveryHour> byBucket = hours.ToLookup(hour => period.BucketOf(hour.Hour));

        List<DeliveryPoint> points = period.Buckets
            .Select(bucket =>
            {
                List<DeliveryHour> entries = byBucket[bucket].ToList();
                return new DeliveryPoint(
                    bucket,
                    entries.Sum(entry => entry.Delivered),
                    entries.Sum(entry => entry.Requests),
                    entries.Sum(entry => entry.Failures),
                    entries.Sum(entry => entry.Rejected),
                    MeanDelay(entries));
            })
            .ToList();

        return new DeliveryReport(
            Header(period),
            hours.Sum(hour => hour.Delivered),
            hours.Sum(hour => hour.Requests),
            hours.Sum(hour => hour.Failures),
            hours.Sum(hour => hour.Rejected),
            MeanDelay(hours),
            points);
    }

    public InsightReport Insights(ReportPeriod period)
    {
        IReadOnlyList<PlatformEvent> events = _reports.GetInsightEvents(period);
        Dictionary<string, InsightStatus> statuses = _engine.GetInsights().ToDictionary(insight => insight.Id, insight => insight.Status);
        Dictionary<DateTimeOffset, int> byBucket = events
            .GroupBy(entry => period.BucketOf(entry.OccurredAt))
            .ToDictionary(group => group.Key, group => group.Count());

        List<Occurrence> occurrences = events
            .Select(entry => new Occurrence(
                entry.OccurredAt,
                entry.Insight!.Kind,
                Enum.Parse<InsightSeverity>(entry.Insight.Severity, ignoreCase: true),
                entry.Insight.Title,
                entry.Insight.Message,
                statuses.TryGetValue(entry.Insight.Id, out InsightStatus status) ? status : null))
            .ToList();

        List<KindSummary> kinds = occurrences
            .GroupBy(occurrence => occurrence.Kind)
            .Select(group => new KindSummary(
                group.Key, group.Max(item => item.Severity), group.Count(), group.Max(item => item.At)))
            .OrderByDescending(kind => kind.Count)
            .ToList();

        return new InsightReport(
            Header(period),
            events.Count,
            _reports.GetInsightEvents(period.Previous).Count,
            kinds,
            period.Buckets.Select(bucket => new CountPoint(bucket, byBucket.GetValueOrDefault(bucket))).ToList(),
            occurrences.Take(MaxOccurrences).ToList());
    }

    /// <summary>
    /// Tempo no ar só sobre o período em que o estado do leitor é conhecido: antes do primeiro
    /// registro dele e depois de sair da configuração não há o que afirmar.
    /// </summary>
    internal static (ReaderUptime Uptime, List<Outage> Outages) MeasureUptime(
        string readerId, IReadOnlyList<PlatformEvent> events, DateTimeOffset from, DateTimeOffset end)
    {
        List<Outage> outages = [];
        double known = 0;
        DateTimeOffset? knownSince = null;
        DateTimeOffset? downSince = null;
        string? reason = null;

        foreach (PlatformEvent entry in events)
        {
            bool online = entry.Type == EventTypes.ReaderOnline;
            DateTimeOffset at = entry.OccurredAt < from ? from : entry.OccurredAt;
            bool removed = !online && entry.Reason == EventTypes.ReaderRemovedReason;

            if ((online || removed) && downSince is { } start)
            {
                outages.Add(new Outage(readerId, start, at, (at - start).TotalSeconds, reason));
                downSince = null;
            }
            else if (!online && !removed && downSince is null)
            {
                downSince = at;
                reason = entry.Reason;
            }

            if (removed)
            {
                known += knownSince is { } since ? (at - since).TotalSeconds : 0;
                knownSince = null;
            }
            else
            {
                knownSince ??= at;
            }
        }

        if (downSince is { } open && end > open)
        {
            outages.Add(new Outage(readerId, open, null, (end - open).TotalSeconds, reason));
        }

        outages.RemoveAll(outage => outage.Seconds < MinOutageSeconds);
        known += knownSince is { } current ? Math.Max(0, (end - current).TotalSeconds) : 0;
        double down = outages.Sum(outage => outage.Seconds);

        return (new ReaderUptime(
            readerId,
            known > 0 ? Math.Clamp(1 - (down / known), 0, 1) : null,
            known,
            down,
            outages.Count,
            outages.Count == 0 ? 0 : outages.Max(outage => outage.Seconds)), outages);
    }

    private List<AntennaUsage> SummarizeAntennas(ReportPeriod period)
    {
        ZoneMap zones = new(_options.Current.Zones, _options.Current.Flows);
        List<DateTimeOffset> buckets = period.Buckets.ToList();

        return _reports.GetAntennaHours(period)
            .GroupBy(hour => (hour.ReaderId, hour.Antenna))
            .OrderBy(group => group.Key.ReaderId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.Antenna)
            .Select(group =>
            {
                ILookup<DateTimeOffset, int> reads = group.ToLookup(hour => period.BucketOf(hour.Hour), hour => hour.Reads);
                int rssiCount = group.Sum(hour => hour.RssiCount);

                return new AntennaUsage(
                    group.Key.ReaderId,
                    group.Key.Antenna,
                    zones.Resolve(group.Key.ReaderId, group.Key.Antenna),
                    group.Sum(hour => (long)hour.Reads),
                    group.Sum(hour => (long)hour.Ignored),
                    group.Sum(hour => hour.Sightings),
                    group.Sum(hour => hour.Ghosts),
                    rssiCount == 0 ? null : group.Sum(hour => hour.RssiSum) / rssiCount,
                    buckets.Select(bucket => reads[bucket].Sum(count => (long)count)).ToList());
            })
            .ToList();
    }

    private MovementTotals MovementTotals(ReportPeriod period)
    {
        (int entries, int moves, int exits) = Sum(_reports.CountTagEvents(period));
        return new MovementTotals(entries, moves, exits, _reports.CountDistinctTags(period));
    }

    private static (int Entries, int Moves, int Exits) Sum(IEnumerable<(DateTimeOffset Bucket, string Type, int Count)> rows)
    {
        Dictionary<string, int> totals = rows
            .GroupBy(row => row.Type)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Count));

        return (
            totals.GetValueOrDefault(EventTypes.TagEntered),
            totals.GetValueOrDefault(EventTypes.TagMoved),
            totals.GetValueOrDefault(EventTypes.TagDeparted));
    }

    private static double? MeanDelay(IReadOnlyCollection<DeliveryHour> hours)
    {
        int delivered = hours.Sum(hour => hour.Delivered);
        return delivered == 0 ? null : hours.Sum(hour => hour.DelaySeconds) / delivered;
    }

    private static double Percentile(List<double> sorted, double fraction)
    {
        return sorted[(int)Math.Round((sorted.Count - 1) * fraction)];
    }

    private static ProductKey KeyOf(TagIdentity identity)
    {
        return new ProductKey(identity.Gtin, identity.CompanyPrefix, identity.Scheme);
    }

    private ReportHeader Header(ReportPeriod period)
    {
        string bucket = period.BucketWidth == TimeSpan.FromDays(1) ? "day" : "hour";
        return new ReportHeader(period.From, period.To, bucket, _reports.GetHistoryStart());
    }

    private readonly record struct ProductKey(string? Gtin, string? CompanyPrefix, string Scheme);
}

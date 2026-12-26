using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Api;

/// <summary>Consolida o log de eventos em indicadores de operação.</summary>
public sealed class AnalyticsService
{
    private const int DwellSampleLimit = 50_000;

    private readonly PlatformStore _store;
    private readonly TimeProvider _time;

    public AnalyticsService(PlatformStore store, TimeProvider time)
    {
        _store = store;
        _time = time;
    }

    public Analytics Build(int hours)
    {
        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset currentHour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        DateTimeOffset since = currentHour.AddHours(1 - hours);

        IReadOnlyDictionary<DateTimeOffset, int> entries = _store.HourlyEntries(since, currentHour.AddHours(1));
        List<HourCount> byHour = Enumerable.Range(0, hours)
            .Select(offset => since.AddHours(offset))
            .Select(hour => new HourCount(hour, entries.GetValueOrDefault(hour)))
            .ToList();
        HourCount peak = byHour.MaxBy(hour => hour.Entries)!;

        return new Analytics
        {
            Hours = hours,
            Entries = byHour.Sum(hour => hour.Entries),
            EntriesByHour = byHour,
            PeakHour = peak.Entries == 0 ? null : peak,
            Zones = BuildZones(since),
            Flows = _store.CountFlows(since).Select(flow => new FlowActivity(flow.Name, flow.Count)).ToList()
        };
    }

    private List<ZoneActivity> BuildZones(DateTimeOffset since)
    {
        Dictionary<string, List<double>> dwells = _store.Dwells(since, DwellSampleLimit)
            .GroupBy(dwell => dwell.Zone, dwell => dwell.Seconds)
            .ToDictionary(group => group.Key, group => group.Order().ToList());

        return _store.CountEntriesByZone(since)
            .Select(zone =>
            {
                List<double>? durations = dwells.GetValueOrDefault(zone.Name);
                return new ZoneActivity(zone.Name, zone.Count, Percentile(durations, 0.5), Percentile(durations, 0.9));
            })
            .ToList();
    }

    private static double? Percentile(List<double>? sorted, double fraction)
    {
        return sorted is { Count: > 0 } ? sorted[(int)Math.Round((sorted.Count - 1) * fraction)] : null;
    }
}

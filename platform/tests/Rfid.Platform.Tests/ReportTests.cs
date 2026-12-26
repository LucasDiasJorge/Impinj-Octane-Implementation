using Microsoft.Extensions.Logging.Abstractions;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Host.Reports;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Tests;

public sealed class ReportTests : IDisposable
{
    private static readonly TimeSpan Brasilia = TimeSpan.FromHours(-3);
    private static readonly DateTimeOffset Noon = SampleEvents.Start;

    private readonly TemporaryStore _temporary = new(options =>
    {
        options.Zones["doca"] = new ZoneOptions { Sources = ["portal:1"] };
        options.Flows.Add(new FlowOptions { Name = "Expedição", From = "doca", To = "patio" });
    });

    private readonly ReportService _reports;

    public ReportTests()
    {
        PlatformEngine engine = new(_temporary.Options, Noon);
        UsageRecorder usage = new(
            engine, new DeliveryMonitor(_temporary.Store, _temporary.Live), _temporary.Store, NullLogger<UsageRecorder>.Instance);
        _reports = new ReportService(new ReportStore(_temporary.Database), _temporary.Store, engine, usage, _temporary.Live);
    }

    public void Dispose()
    {
        _temporary.Dispose();
    }

    [Fact]
    public void BucketsFollowTheViewersDay()
    {
        // 01h UTC do dia 12 ainda é dia 11 em Brasília.
        ReportPeriod period = new(Noon.AddDays(-3), Noon.AddDays(1), Brasilia);

        Assert.Equal(new DateTimeOffset(2026, 3, 11, 0, 0, 0, Brasilia), period.BucketOf(Noon.AddHours(13)));
        Assert.Equal([8, 9, 10, 11, 12], period.Buckets.Select(bucket => bucket.Day));
        Assert.Equal(25, new ReportPeriod(Noon.AddMinutes(-90), Noon.AddHours(23), Brasilia).Buckets.Count());
    }

    [Fact]
    public void MovementComparesWithThePreviousPeriodAndIgnoresRenamedZones()
    {
        Append(
            SampleEvents.Tag(EventTypes.TagEntered, "AA01", second: -86_400),
            SampleEvents.Tag(EventTypes.TagEntered, "AA01"),
            SampleEvents.Tag(EventTypes.TagEntered, "AA02", second: 3_600),
            SampleEvents.Tag(EventTypes.TagMoved, "AA02", 3_700, "patio") with { PreviousZone = "doca", DwellSeconds = 100 },
            SampleEvents.Tag(EventTypes.TagMoved, "AA02", 3_800, "quintal") with { PreviousZone = "patio", Reason = "reconfigured" },
            SampleEvents.Tag(EventTypes.TagDeparted, "AA02", 3_900, "quintal") with { DwellSeconds = 200 });

        MovementReport report = _reports.Movement(Day());

        Assert.Equal(new MovementTotals(2, 1, 1, 2), report.Totals);
        Assert.Equal(new MovementTotals(1, 0, 0, 1), report.Previous);
        Assert.Equal(24, report.Points.Count);
        Assert.Equal([1, 1], report.Points.Where(point => point.Entries > 0).Select(point => point.Entries));
        Assert.Equal(new ZoneMovement("doca", 2, 1, 2), report.Zones[0]);
        Assert.Contains(new ZoneMovement("quintal", 0, 1, 1), report.Zones);
    }

    [Fact]
    public void TheHeaderTellsWhereTheHistoryStarts()
    {
        Assert.Null(_reports.Movement(Day()).Period.HistoryStart);

        Append(SampleEvents.Tag(EventTypes.TagEntered, "AA01", second: 60), SampleEvents.Tag(EventTypes.TagEntered, "AA02", second: -60));

        Assert.Equal(Noon.AddSeconds(-60), _reports.Movement(Day()).Period.HistoryStart);

        // Quem continua presente sobrevive à limpeza, mas não faz o histórico parecer mais longo.
        _temporary.Store.Prune(Noon.AddHours(1));
        _temporary.Store.Prune(Noon.AddHours(-5));

        Assert.NotEmpty(_temporary.Store.QueryEvents(new EventQuery()));
        Assert.Equal(Noon.AddHours(1), _reports.Movement(Day()).Period.HistoryStart);
    }

    [Fact]
    public void ConfiguredFlowsAppearEvenWithoutMovement()
    {
        FlowSummary empty = Assert.Single(_reports.Flows(Day()).Flows);
        Assert.Equal(("Expedição", 0), (empty.Flow, empty.Total));

        Append(
            SampleEvents.Tag(EventTypes.TagMoved, "AA01") with { Flow = "Expedição", DwellSeconds = 1 },
            SampleEvents.Tag(EventTypes.TagMoved, "AA01", 60) with { Flow = "Expedição", DwellSeconds = 1 },
            SampleEvents.Tag(EventTypes.TagMoved, "AA02", 90) with { Flow = "Antigo", DwellSeconds = 1 });

        IReadOnlyList<FlowSummary> flows = _reports.Flows(Day()).Flows;
        Assert.Equal([("Expedição", 2, 1), ("Antigo", 1, 1)], flows.Select(flow => (flow.Flow, flow.Total, flow.DistinctTags)));
        Assert.Equal(2, flows[0].Points.Sum(point => point.Count));
    }

    [Fact]
    public void DwellSummarizesEachZone()
    {
        Append(Enumerable.Range(1, 10)
            .Select(minute => SampleEvents.Tag(EventTypes.TagDeparted, $"AA{minute:D2}") with { DwellSeconds = minute * 60 })
            .ToArray());

        DwellReport report = _reports.Dwell(Day());

        ZoneDwell zone = Assert.Single(report.Zones);
        Assert.Equal((10, 540, 600), (zone.Count, zone.P90Seconds, zone.MaxSeconds));
        Assert.Equal([0, 4, 6, 0, 0, 0, 0], zone.Histogram);
        Assert.Equal(("AA10", 600.0), (report.Longest[0].Epc, report.Longest[0].Seconds));
    }

    [Fact]
    public void ProductsGroupTagsByGtin()
    {
        Append(
            SampleEvents.Tag(EventTypes.TagEntered, "3074257BF7194E4000001A85"),
            SampleEvents.Tag(EventTypes.TagEntered, "3074257BF7194E4000001A86", 10),
            SampleEvents.Tag(EventTypes.TagEntered, "3074257BF7194E4000001A86", 20),
            SampleEvents.Tag(EventTypes.TagEntered, "AA01", 30));

        ProductReport report = _reports.Products(Day());

        Assert.Equal(2, report.TotalProducts);
        Assert.Equal((3, 2), (report.Products[0].Entries, report.Products[0].DistinctTags));
        Assert.Equal("80614141123458", report.Products[0].Gtin);
        Assert.Null(report.Products[1].Gtin);
        Assert.Equal(["0614141", null], report.Companies.Select(company => company.CompanyPrefix));
    }

    [Fact]
    public void PeaksAverageByWeekdayInTheViewersTime()
    {
        // Duas quartas-feiras às 9h de Brasília (12h UTC), com 3 e 1 entradas.
        Append(
            SampleEvents.Tag(EventTypes.TagEntered, "AA01", -7 * 86_400),
            SampleEvents.Tag(EventTypes.TagEntered, "AA01"),
            SampleEvents.Tag(EventTypes.TagEntered, "AA02", 1),
            SampleEvents.Tag(EventTypes.TagEntered, "AA03", 2));

        PeakReport report = _reports.Peaks(new ReportPeriod(Noon.AddDays(-10), Noon.AddDays(1), Brasilia));

        HourCell cell = Assert.Single(report.Cells, candidate => candidate.Entries > 0);
        Assert.Equal((3, 9, 4, 2.0), (cell.Weekday, cell.Hour, cell.Entries, cell.Average));
        Assert.Equal(2, report.Occurrences[3]);
        Assert.Equal(7 * 24, report.Cells.Count);
    }

    [Fact]
    public void UptimeCountsOnlyWhatIsKnown()
    {
        DateTimeOffset from = Noon;
        DateTimeOffset end = Noon.AddHours(10);

        // Conectou 2 h depois do início, caiu por 1 h e está fora do ar há 1 h.
        (ReaderUptime uptime, List<Outage> outages) = ReportService.MeasureUptime("portal",
            [Reader(true, 2), Reader(false, 4, "cabo"), Reader(true, 5), Reader(false, 9)], from, end);

        Assert.Equal((8 * 3_600, 2 * 3_600, 2), (uptime.KnownSeconds, uptime.DownSeconds, uptime.Outages));
        Assert.Equal(0.75, uptime.Availability!.Value, 3);
        Assert.Equal("cabo", outages[0].Reason);
        Assert.Null(outages[1].End);

        // Já estava fora do ar antes do período.
        Assert.Equal(0.9, ReportService.MeasureUptime("portal", [Reader(false, -5), Reader(true, 1)], from, end)
            .Uptime.Availability!.Value, 3);
        Assert.Null(ReportService.MeasureUptime("portal", [], from, end).Uptime.Availability);

        // Leitor novo que nunca conectou: não há tempo no ar antes da primeira falha.
        Assert.Equal(0, ReportService.MeasureUptime("portal", [Reader(false, 4, "sem rede")], from, end).Uptime.Availability);
    }

    [Fact]
    public void RemovingAReaderIsNotAnOutage()
    {
        // 4 h no ar, 1 h fora, removido; volta à configuração 2 h depois e fica no ar.
        (ReaderUptime uptime, List<Outage> outages) = ReportService.MeasureUptime("portal",
            [Reader(true, 0), Reader(false, 4, "cabo"), Reader(false, 5, EventTypes.ReaderRemovedReason), Reader(true, 7)],
            Noon, Noon.AddHours(12));

        Assert.Equal((10 * 3_600, 3_600), (uptime.KnownSeconds, uptime.DownSeconds));
        Assert.Equal(Noon.AddHours(5), Assert.Single(outages).End);

        // Depois de removido, só aparece nos períodos em que ainda existia.
        Append(Reader(true, -48), Reader(false, -30, EventTypes.ReaderRemovedReason));
        Assert.Empty(_reports.Readers(Day(), Noon.AddDays(1)).Readers);
    }

    [Fact]
    public void ReadersReportUsesTheStateBeforeThePeriod()
    {
        Append(Reader(true, -40), Reader(false, 6, "sem rede"), Reader(true, 12));

        ReaderReport report = _reports.Readers(Day(), Noon.AddDays(2));

        Assert.Equal(0.75, Assert.Single(report.Readers).Availability!.Value, 3);
        Assert.Equal("sem rede", Assert.Single(report.Outages).Reason);
    }

    [Fact]
    public void PruningKeepsTheLastStateOfEachReader()
    {
        Append(Reader(true, 0), Reader(false, 1), Reader(true, 2));

        // O estado de antes do corte fica, mesmo havendo outro depois.
        _temporary.Store.Prune(Noon.AddHours(1.5));
        Assert.Equal([1, 2], _temporary.Store.QueryEvents(new EventQuery()).Select(kept => (kept.OccurredAt - Noon).TotalHours));

        _temporary.Store.Prune(Noon.AddDays(30));

        PlatformEvent kept = Assert.Single(_temporary.Store.QueryEvents(new EventQuery()));
        Assert.Equal(Noon.AddHours(2), kept.OccurredAt);
        Assert.Equal(["portal"], _temporary.Store.GetReadersLeftOnline().Readers);
    }

    [Fact]
    public void HourlyCountersAddUp()
    {
        AntennaHour hour = new()
        {
            Hour = Noon, ReaderId = "portal", Antenna = 1, Reads = 10, Ignored = 4, Sightings = 3, Ghosts = 1, RssiSum = -600, RssiCount = 10
        };
        _temporary.Store.AddUsage([new MeterReading([hour], [new RuleHour(Noon, "regra-apagada", 4)])], [new DeliveryHour(Noon) { Requests = 2, Delivered = 5, DelaySeconds = 10 }]);
        _temporary.Store.AddUsage([new MeterReading([hour with { Hour = Noon.AddHours(1) }, hour], [])], [new DeliveryHour(Noon) { Requests = 1, Failures = 1 }]);

        AntennaUsage antenna = Assert.Single(_reports.Readers(Day(), Noon.AddDays(1)).Antennas);
        Assert.Equal(("doca", 30L, 12L, -60.0), (antenna.Zone, antenna.Reads, antenna.Ignored, antenna.MeanRssiDbm));
        Assert.Equal([20L, 10L], antenna.Trend.Take(2));

        FilterReport filter = _reports.Filter(Day());
        Assert.Equal((30L, 12L, 18L), (filter.Reads, filter.Ignored, filter.Points.Sum(point => point.Accepted)));
        Assert.Equal((null, 4L), (Assert.Single(filter.Rules).Name, filter.Rules[0].Reads));

        DeliveryReport delivery = _reports.Delivery(Day());
        Assert.Equal((5, 3, 1, 2.0), (delivery.Delivered, delivery.Requests, delivery.Failures, delivery.MeanDelaySeconds));
    }

    private static ReportPeriod Day()
    {
        return new ReportPeriod(Noon, Noon.AddDays(1), Brasilia);
    }

    private static PlatformEvent Reader(bool online, double hours, string? reason = null)
    {
        return new PlatformEvent
        {
            Type = online ? EventTypes.ReaderOnline : EventTypes.ReaderOffline,
            OccurredAt = Noon.AddHours(hours),
            RecordedAt = Noon.AddHours(hours),
            ReaderId = "portal",
            Reason = reason
        };
    }

    private void Append(params PlatformEvent[] events)
    {
        _temporary.Store.Append(events, _ => false);
    }
}

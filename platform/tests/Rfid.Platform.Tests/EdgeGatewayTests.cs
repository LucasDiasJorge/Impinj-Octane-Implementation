using Microsoft.Extensions.Logging.Abstractions;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Host.Reports;
using Rfid.Platform.Readers;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Tests;

/// <summary>O lado da central, com o relógio na mão do teste.</summary>
public sealed class EdgeGatewayTests : IDisposable
{
    private const string Reader = "remoto";
    private const string Tag = Scenario.SampleEpc;

    private readonly ManualTime _time = new();
    private readonly TemporaryStore _store = new(options =>
        options.Readers[Reader] = new ReaderOptions { Connection = ReaderConnection.Edge });
    private readonly PlatformEngine _engine;
    private readonly EventLog _events;
    private readonly EdgeGateway _gateway;
    private int _nextBatch;

    public EdgeGatewayTests()
    {
        _engine = new PlatformEngine(_store.Options, _time.GetUtcNow());
        _engine.RegisterReader(Reader, "edge", _time.GetUtcNow(), [1], remote: true);
        _events = new EventLog(_store.Store, new DeliverySignal(), _store.Live, NullLogger<EventLog>.Instance);
        _gateway = new EdgeGateway(_engine, _events, new EdgeKeys(_store.Database, _time),
            new EdgeUpdates(_store.Database, new EdgeReleases(_store.Database, _time), _time, NullLogger<EdgeUpdates>.Instance),
            _store.Live, _time, NullLogger<EdgeGateway>.Instance);
    }

    public void Dispose()
    {
        _store.Dispose();
    }

    [Fact]
    public async Task AResentBatchCountsOnce()
    {
        EdgeBatch batch = Batch(0, 5, Reads(1, 2, 3, 4));

        await SyncAsync(batch);
        await SyncAsync(batch);

        Assert.Equal(16, _engine.GetTotals().Reads);
        Assert.Equal([EventTypes.ReaderOnline, EventTypes.TagEntered], Events().Select(entry => entry.Type));
    }

    [Fact]
    public async Task ANetworkOutageIsNotAReaderOutage()
    {
        await SyncAsync(Batch(0, 5, Reads(1, 2, 3, 4)));
        _time.Advance(60);
        _gateway.CheckContact(_time.GetUtcNow());

        Assert.Equal(ReaderState.Offline, _engine.FindReader(Reader)!.State);
        Assert.Equal(EdgeState.Lost, _gateway.Find(Reader)!.State);

        // Voltou com tudo o que leu no meio tempo, inclusive a saída da tag.
        await SyncAsync(Batch(5, 60, Reads(5, 6)));
        _events.Flush();

        PlatformEvent departed = Events().Single(entry => entry.Type == EventTypes.TagDeparted);
        Assert.Equal(At(6), departed.OccurredAt);
        Assert.Equal(ReaderState.Online, _engine.FindReader(Reader)!.State);

        (ReaderUptime uptime, _) = ReportService.MeasureUptime(Reader, ReaderEvents(), At(0), At(65));
        Assert.Equal((1.0, 0), (uptime.Availability, uptime.Outages));
    }

    [Fact]
    public async Task TimeTheEdgeWasOffIsAnOutage()
    {
        await SyncAsync(Batch(0, 10, Reads(1, 2, 3, 9)));
        _time.Advance(25);

        // Reiniciou em 15 segundos. A tag continua lá, e o silêncio do meio não prova que ela saiu.
        await SyncAsync(Batch(25, 26, Reads(25.5)) with { Session = "outra" });

        (ReaderUptime uptime, List<Outage> outages) = ReportService.MeasureUptime(Reader, ReaderEvents(), At(0), At(30));
        Assert.Equal((15.0, 1), (uptime.DownSeconds, uptime.Outages));
        Assert.Equal("o edge ficou um tempo sem ler", outages[0].Reason);
        Assert.DoesNotContain(Events(), entry => entry.Type == EventTypes.TagDeparted);
    }

    [Fact]
    public async Task AReaderThatFellBehindTheEdgeShowsWhy()
    {
        await SyncAsync(Batch(0, 5) with { Online = false, Error = "sem resposta em 127.0.0.1" });

        ReaderStatus status = _engine.FindReader(Reader)!;
        Assert.Equal((ReaderState.Offline, "sem resposta em 127.0.0.1"), (status.State, status.LastError));
        Assert.Equal(EdgeState.Connected, _gateway.Find(Reader)!.State);
    }

    [Fact]
    public async Task AWrongClockOnTheReaderIsCorrected()
    {
        TimeSpan error = TimeSpan.FromDays(-400);
        EdgeBatch batch = Batch(0, 5, Reads(1, 2, 3, 4));

        await SyncAsync(error, batch with { From = batch.From + error, Until = batch.Until + error });

        Assert.Equal(At(1), Events().Single(entry => entry.Type == EventTypes.TagEntered).OccurredAt);
        Assert.Equal(TimeSpan.FromDays(400).TotalSeconds, _engine.FindReader(Reader)!.ClockSkewSeconds);
    }

    [Fact]
    public async Task ConfigurationIsSentOnlyWhenItDiffers()
    {
        EdgeSyncReply first = await SyncAsync();
        Assert.Equal(Reader, first.Config!.ReaderId);
        Assert.False(_gateway.Find(Reader)!.ConfigApplied);

        EdgeSyncReply second = await SyncAsync(revision: first.Config.Revision);
        Assert.Null(second.Config);
        Assert.True(_gateway.Find(Reader)!.ConfigApplied);

        _engine.LoadRules([Scenario.Rule(new() { EpcPrefix = "AA" }), Scenario.Rule(new() { ReaderIds = ["outro"] })], _time.GetUtcNow());
        EdgeSyncReply third = await SyncAsync(revision: first.Config.Revision);
        Assert.NotEqual(first.Config.Revision, third.Config!.Revision);
        Assert.Equal("AA", Assert.Single(third.Config.Rules).Match.EpcPrefix);
    }

    [Fact]
    public async Task WithoutARecordingThereIsNoConfirmation()
    {
        Task<EdgeSyncReply?> waiting = _gateway.SyncAsync(Reader, Sync(TimeSpan.Zero, null), CancellationToken.None);
        _gateway.Process();
        Assert.False(waiting.IsCompleted);

        _gateway.Confirm(saved: false);
        Assert.Null(await waiting);

        _gateway.Close();
        Assert.Null(await _gateway.SyncAsync(Reader, Sync(TimeSpan.Zero, null), CancellationToken.None));
    }

    private Task<EdgeSyncReply> SyncAsync(params EdgeBatch[] batches)
    {
        return SyncAsync(TimeSpan.Zero, batches);
    }

    private async Task<EdgeSyncReply> SyncAsync(TimeSpan clockError, params EdgeBatch[] batches)
    {
        if (batches.Length > 0 && batches[^1].Until - clockError > _time.GetUtcNow())
        {
            _time.Advance((batches[^1].Until - clockError - _time.GetUtcNow()).TotalSeconds);
        }

        return await RunAsync(Sync(clockError, null, batches));
    }

    private Task<EdgeSyncReply> SyncAsync(string revision)
    {
        return RunAsync(Sync(TimeSpan.Zero, revision));
    }

    private async Task<EdgeSyncReply> RunAsync(EdgeSync sync)
    {
        Task<EdgeSyncReply?> waiting = _gateway.SyncAsync(Reader, sync, CancellationToken.None);
        _gateway.Process();
        _gateway.Confirm(_events.Flush());
        return (await waiting)!;
    }

    private EdgeSync Sync(TimeSpan clockError, string? revision, params EdgeBatch[] batches)
    {
        return new EdgeSync
        {
            Batches = batches,
            Edge = new EdgeReport
            {
                Session = batches.LastOrDefault()?.Session ?? "s",
                SentAt = _time.GetUtcNow() + clockError,
                Clock = _time.GetUtcNow() + clockError,
                StartedAt = At(0),
                Version = "1.0.0",
                Runtime = "teste",
                Revision = revision
            }
        };
    }

    private EdgeBatch Batch(double from, double until, params EdgeRead[] reads)
    {
        return new EdgeBatch
        {
            Id = $"b{_nextBatch++}",
            Session = "s",
            From = At(from),
            Until = At(until),
            Online = true,
            Reads = reads.Select(read => read with { At = read.At - (long)(from * 1000) }).ToList()
        };
    }

    private static EdgeRead[] Reads(params double[] seconds)
    {
        return seconds.Select(second => new EdgeRead { Epc = Tag, Antenna = 1, Rssi = -55, At = (long)(second * 1000), Count = 4 }).ToArray();
    }

    private static DateTimeOffset At(double second)
    {
        return SampleEvents.Start.AddSeconds(second);
    }

    private IReadOnlyList<PlatformEvent> Events()
    {
        return _store.Store.QueryEvents(new() { Limit = 100 });
    }

    private List<PlatformEvent> ReaderEvents()
    {
        return Events().Where(entry => entry.Type is EventTypes.ReaderOnline or EventTypes.ReaderOffline)
            .OrderBy(entry => entry.OccurredAt).ThenBy(entry => entry.Sequence).ToList();
    }
}

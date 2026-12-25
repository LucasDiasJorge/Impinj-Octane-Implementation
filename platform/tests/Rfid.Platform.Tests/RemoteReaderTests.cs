using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Stats;

namespace Rfid.Platform.Tests;

/// <summary>Leituras que chegam agrupadas e atrasadas, como as de um edge.</summary>
public sealed class RemoteReaderTests
{
    private const string Tag = Scenario.SampleEpc;
    private const string Edge = "remoto";

    private readonly Scenario _scenario = new();
    private readonly DateTimeOffset _start;

    public RemoteReaderTests()
    {
        _start = _scenario.Now;
        _scenario.Engine.RegisterReader(Edge, "edge", _start, [1, 2], remote: true);
        _scenario.Engine.SetReaderState(Edge, ReaderState.Online, _start);
    }

    [Fact]
    public void AGroupWeighsAsMuchAsItsReads()
    {
        _scenario.Apply(Scenario.Rule(new RuleMatch { Epcs = [Scenario.Epc(1)] }));

        Replay(until: 1, Read(Tag, 1, count: 4), Read(Scenario.Epc(1), 1, count: 9));

        Assert.Equal([EventTypes.TagEntered], _scenario.EventTypes);
        Assert.Equal(4, _scenario.Events[0].ReadCount);
        Assert.Equal(13, _scenario.Engine.GetTotals().Reads);
        Assert.Equal(9, _scenario.Engine.GetTotals().IgnoredReads);
        Assert.Equal(13, _scenario.Engine.GetTraffic(_start.AddSeconds(1)).Points.Sum(point => point.Total));

        MeterReading meter = _scenario.Engine.DrainMeter();
        AntennaHour hour = Assert.Single(meter.Antennas);
        Assert.Equal((13, 9, -60.0), (hour.Reads, hour.Ignored, hour.RssiSum / hour.RssiCount));
        Assert.Equal(9, Assert.Single(meter.Rules).Reads);
    }

    [Fact]
    public void OneWeakGlimpseIsStillAGhost()
    {
        Replay(until: 1, Read(Tag, 1, count: 1));
        Replay(until: 10);

        Assert.Empty(_scenario.Events);
        Assert.Equal(1, _scenario.Engine.GetTotals().GhostTags);
    }

    [Fact]
    public void SilenceOnlyCountsOnceTheReaderConfirmsIt()
    {
        Replay(until: 5, Enumerable.Range(1, 5).Select(second => Read(Tag, second)).ToArray());

        // A rede caiu: para a central passaram dez minutos, mas ninguém disse que a tag saiu.
        _scenario.Wait(TimeSpan.FromMinutes(10));
        Assert.Equal([EventTypes.TagEntered], _scenario.EventTypes);

        Replay(until: 60);

        PlatformEvent departed = _scenario.Events[^1];
        Assert.Equal(EventTypes.TagDeparted, departed.Type);
        Assert.Equal(_start.AddSeconds(5), departed.OccurredAt);
        Assert.Equal(_scenario.Now, departed.RecordedAt);
    }

    [Fact]
    public void ABacklogTellsTheWholeStory()
    {
        _scenario.Wait(TimeSpan.FromHours(1));

        // Tudo em um lote só: entrou na zona 1, saiu, e voltou dois minutos depois na zona 2.
        Replay(until: 300, [
            .. Enumerable.Range(1, 10).Select(second => Read(Tag, second)),
            .. Enumerable.Range(130, 10).Select(second => Read(Tag, second, antenna: 2))
        ]);

        Assert.Equal(
            [EventTypes.TagEntered, EventTypes.TagDeparted, EventTypes.TagEntered, EventTypes.TagDeparted], _scenario.EventTypes);
        Assert.Equal([1, 10, 130, 139], _scenario.Events.Select(item => (int)(item.OccurredAt - _start).TotalSeconds));
        Assert.Equal(_scenario.Events[0].Zone, _scenario.Events[2].PreviousZone);
    }

    [Fact]
    public void LateReadsDoNotPullATagBackFromAnotherReader()
    {
        _scenario.Wait(TimeSpan.FromSeconds(60));
        _scenario.ReadFor(TimeSpan.FromSeconds(10), Tag);
        string? zone = _scenario.Events[0].Zone;

        // O edge vira a tag antes de ela chegar aqui, mas só agora conseguiu contar, e com sinal melhor.
        Replay(until: 40, Enumerable.Range(20, 20).Select(second => Read(Tag, second, rssi: -30)).ToArray());
        _scenario.Read(Tag);

        Assert.Equal([EventTypes.TagEntered], _scenario.EventTypes);
        Assert.Equal(zone, _scenario.Engine.FindPresentTag(Tag)!.Presence.Zone);
        Assert.Equal(Scenario.Reader, _scenario.Engine.FindPresentTag(Tag)!.Presence.ReaderId);
    }

    [Fact]
    public void AnEntryOlderThanTheDepartureIsNotAReturn()
    {
        _scenario.Wait(TimeSpan.FromSeconds(60));
        _scenario.ReadFor(TimeSpan.FromSeconds(5), Tag);
        _scenario.Wait(TimeSpan.FromSeconds(30));

        Replay(until: 50, Enumerable.Range(20, 5).Select(second => Read(Tag, second)).ToArray());

        PlatformEvent late = _scenario.Events[2];
        Assert.Equal((EventTypes.TagEntered, _start.AddSeconds(20)), (late.Type, late.OccurredAt));
        Assert.Null(late.PreviousZone);
        Assert.Equal(EventTypes.TagDeparted, _scenario.Events[3].Type);
    }

    [Fact]
    public void ChangingAntennasKeepsTheReaderOnline()
    {
        Replay(until: 5, Enumerable.Range(1, 5).Select(second => Read(Tag, second, antenna: 2)).ToArray());

        _scenario.Engine.UpdateReader(Edge, "edge", [1]);
        Replay(until: 6, Read(Scenario.Epc(5), 6, antenna: 2));

        Assert.Equal(ReaderState.Online, _scenario.Engine.FindReader(Edge)!.State);
        Assert.Equal(20, _scenario.Engine.GetTotals().Reads);
    }

    [Fact]
    public void AnUnknownReaderIsHarmless()
    {
        Assert.Empty(_scenario.Engine.Replay("ninguem", [Read(Tag, 1) with { ReaderId = "ninguem" }], _start, _start));
        Assert.Empty(_scenario.Engine.SetReaderState("ninguem", ReaderState.Online, _start));
    }

    private TagRead Read(string epc, double second, int antenna = 1, double rssi = -60, int count = 4)
    {
        return new TagRead
        {
            ReaderId = Edge,
            Epc = epc,
            Antenna = antenna,
            RssiDbm = rssi,
            ReceivedAt = _start.AddSeconds(second),
            Count = count
        };
    }

    private void Replay(double until, params TagRead[] reads)
    {
        _scenario.Events.AddRange(_scenario.Engine.Replay(Edge, reads, _start.AddSeconds(until), _scenario.Now));
    }
}

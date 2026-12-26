using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;

namespace Rfid.Platform.Tests;

public sealed class PresenceTests
{
    private const string Tag = Scenario.SampleEpc;

    [Fact]
    public void ManyReadsBecomeOneEntryAndOneDeparture()
    {
        Scenario scenario = new();

        scenario.ReadFor(TimeSpan.FromSeconds(20), Tag);
        scenario.Wait(TimeSpan.FromSeconds(30));

        Assert.Equal([EventTypes.TagEntered, EventTypes.TagDeparted], scenario.EventTypes);
        Assert.Equal("80614141123458", scenario.Events[0].Tag!.Gtin);
        Assert.Equal(19.5, scenario.Events[1].DwellSeconds);
        Assert.Equal("timeout", scenario.Events[1].Reason);
    }

    [Fact]
    public void DepartureIsDatedAtTheLastRead()
    {
        Scenario scenario = new();
        scenario.ReadFor(TimeSpan.FromSeconds(5), Tag);
        DateTimeOffset lastRead = scenario.Now.AddSeconds(-0.5);

        scenario.Wait(TimeSpan.FromSeconds(30));

        Assert.Equal(lastRead, scenario.Events[^1].OccurredAt);
        Assert.Equal(scenario.Now, scenario.Events[^1].RecordedAt);
    }

    [Fact]
    public void GlimpseNeverBecomesAnEvent()
    {
        Scenario scenario = new();

        scenario.Read(Tag, rssi: -72);
        scenario.Wait(TimeSpan.FromSeconds(10));

        Assert.Empty(scenario.Events);
        Assert.Equal(1, scenario.Engine.GetTotals().GhostTags);
    }

    [Fact]
    public void StrongSignalConfirmsImmediately()
    {
        Scenario scenario = new();

        scenario.Read(Tag, rssi: -40);

        Assert.Equal([EventTypes.TagEntered], scenario.EventTypes);
    }

    [Fact]
    public void MovementNamesTheBusinessFlow()
    {
        Scenario scenario = new();

        scenario.ReadFor(TimeSpan.FromSeconds(5), Tag, antenna: 1);
        scenario.ReadFor(TimeSpan.FromSeconds(5), Tag, antenna: 2);

        PlatformEvent moved = Assert.Single(scenario.Events, platformEvent => platformEvent.Type == EventTypes.TagMoved);
        Assert.Equal(("dentro", "fora", "Expedição"), (moved.PreviousZone, moved.Zone, moved.Flow));
    }

    [Fact]
    public void TagBetweenTwoAntennasDoesNotPingPong()
    {
        Scenario scenario = new();
        Random random = new(1);

        for (int index = 0; index < 400; index++)
        {
            scenario.Read(Tag, antenna: 1 + (index % 2), rssi: -60 + (random.NextDouble() * 3));
            scenario.Wait(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal([EventTypes.TagEntered], scenario.EventTypes);
    }

    [Fact]
    public void SlowTagEarnsALongerTimeout()
    {
        Scenario scenario = new(options => options.Presence.ConfirmWindowSeconds = 30);

        // Uma tag lida a cada 8 s estouraria o timeout mínimo de 5 s entre uma leitura e outra.
        scenario.ReadFor(TimeSpan.FromMinutes(5), Tag, everySeconds: 8);

        Assert.Equal([EventTypes.TagEntered], scenario.EventTypes);
    }

    [Fact]
    public void FalseDepartureDoublesTheTolerance()
    {
        Scenario scenario = new();
        scenario.ReadFor(TimeSpan.FromSeconds(10), Tag);
        double before = scenario.Engine.FindPresentTag(Tag)!.Presence.TimeoutSeconds;

        scenario.Wait(TimeSpan.FromSeconds(8));
        scenario.ReadFor(TimeSpan.FromSeconds(10), Tag);

        Assert.Equal(before * 2, scenario.Engine.FindPresentTag(Tag)!.Presence.TimeoutSeconds);
    }

    [Fact]
    public void ReaderOutageDoesNotInventDepartures()
    {
        Scenario scenario = new();
        scenario.ReadFor(TimeSpan.FromSeconds(10), Tag);

        scenario.Engine.SetReaderState(Scenario.Reader, ReaderState.Offline, scenario.Now, "cabo");
        scenario.Wait(TimeSpan.FromMinutes(10));
        scenario.Engine.SetReaderState(Scenario.Reader, ReaderState.Online, scenario.Now);
        scenario.Wait(TimeSpan.FromSeconds(2));
        scenario.ReadFor(TimeSpan.FromSeconds(10), Tag);

        Assert.Equal([EventTypes.TagEntered], scenario.EventTypes);
    }

    [Fact]
    public void TagThatLeftDuringTheOutageDepartsAfterReconnection()
    {
        Scenario scenario = new();
        scenario.ReadFor(TimeSpan.FromSeconds(10), Tag);
        scenario.Engine.SetReaderState(Scenario.Reader, ReaderState.Offline, scenario.Now);
        scenario.Wait(TimeSpan.FromMinutes(10));

        scenario.Engine.SetReaderState(Scenario.Reader, ReaderState.Online, scenario.Now);
        scenario.Wait(TimeSpan.FromSeconds(30));

        Assert.Equal([EventTypes.TagEntered, EventTypes.TagDeparted], scenario.EventTypes);
    }

    [Fact]
    public void RestoredTagDoesNotEnterTwice()
    {
        Scenario scenario = new();
        scenario.Engine.Restore(
            [new RestoredPresence(Tag, null, "dentro", Scenario.Reader, 1, scenario.Now.AddHours(-2), scenario.Now.AddHours(-2), scenario.Now.AddMinutes(-1))],
            [], scenario.Now);

        scenario.ReadFor(TimeSpan.FromSeconds(10), Tag);
        scenario.Wait(TimeSpan.FromSeconds(30));

        PlatformEvent departed = Assert.Single(scenario.Events);
        Assert.Equal(EventTypes.TagDeparted, departed.Type);
        Assert.InRange(departed.DwellSeconds!.Value, 7200, 7215);
    }

    [Fact]
    public void NewRuleClosesThePresenceOfTagsItIgnores()
    {
        Scenario scenario = new();
        scenario.ReadFor(TimeSpan.FromSeconds(5), Tag);

        scenario.Apply(Scenario.Rule(new RuleMatch { Epcs = [Tag] }));
        scenario.ReadFor(TimeSpan.FromSeconds(5), Tag);
        scenario.Wait(TimeSpan.FromSeconds(30));

        Assert.Equal([EventTypes.TagEntered, EventTypes.TagDeparted], scenario.EventTypes);
        Assert.Equal("ignored", scenario.Events[1].Reason);
    }

    [Fact]
    public void MemoryStaysBounded()
    {
        Scenario scenario = new(options => options.Presence.MaxTrackedTags = 10);

        for (int number = 0; number < 50; number++)
        {
            scenario.Read(Scenario.Epc(number), rssi: -40);
        }

        Assert.Equal(10, scenario.Engine.GetTotals().PresentTags);
        Assert.Equal(40, scenario.Engine.GetTotals().OverflowReads);
    }

    [Fact]
    public void ZoneMapRejectsAmbiguousConfiguration()
    {
        Assert.Throws<ArgumentException>(() => new ZoneMap(new Dictionary<string, ZoneOptions>
        {
            ["a"] = new() { Sources = ["portal:1"] },
            ["b"] = new() { Sources = ["PORTAL:1"] }
        }));
        Assert.Throws<ArgumentException>(() => new ZoneMap(new Dictionary<string, ZoneOptions>
        {
            ["a"] = new() { Sources = ["portal"] }
        }));
    }
}

using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Tests;

public sealed class StoreTests : IDisposable
{
    private readonly TemporaryStore _temporary = new();

    private PlatformStore Store => _temporary.Store;

    public void Dispose()
    {
        _temporary.Dispose();
    }

    [Fact]
    public void EventsKeepOrderAndCursorNeverSkips()
    {
        Append(Enumerable.Range(0, 25).Select(second => SampleEvents.Tag(EventTypes.TagEntered, second: second)));

        IReadOnlyList<PlatformEvent> first = Store.QueryEvents(new EventQuery { Limit = 10 });
        IReadOnlyList<PlatformEvent> rest = Store.QueryEvents(new EventQuery { After = first[^1].Sequence, Limit = 100 });

        Assert.Equal(25, first.Count + rest.Count);
        Assert.Equal(first[^1].Sequence + 1, rest[0].Sequence);
        Assert.Equal(SampleEvents.Start.AddSeconds(24), rest[^1].OccurredAt);
    }

    [Fact]
    public void OnlyTagsWithoutDepartureAreRestored()
    {
        Append(
        [
            SampleEvents.Tag(EventTypes.TagEntered, "AA01"),
            SampleEvents.Tag(EventTypes.TagEntered, "AA02"),
            SampleEvents.Tag(EventTypes.TagMoved, "AA02", second: 5, zone: "patio"),
            SampleEvents.Tag(EventTypes.TagDeparted, "AA01", second: 9)
        ]);
        Store.SaveLastAlive(SampleEvents.Start.AddMinutes(10));

        RestoredPresence open = Assert.Single(_temporary.Reopen().GetOpenPresences());

        Assert.Equal(("AA02", "patio"), (open.Epc, open.Zone));
        Assert.Equal(SampleEvents.Start, open.EnteredAt);
        Assert.Equal(SampleEvents.Start.AddSeconds(5), open.ZoneSince);
        Assert.Equal(SampleEvents.Start.AddMinutes(10), open.LastSeen);
    }

    [Fact]
    public void PruneKeepsWhatIsStillNeeded()
    {
        Append([SampleEvents.Tag(EventTypes.TagEntered, "AA01"), SampleEvents.Tag(EventTypes.TagDeparted, "AA01")]);
        Append([SampleEvents.Tag(EventTypes.TagEntered, "AA02")]);
        Append([SampleEvents.Tag(EventTypes.TagEntered, "AA03"), SampleEvents.Tag(EventTypes.TagDeparted, "AA03")], deliver: true);

        Store.Prune(SampleEvents.Start.AddDays(1));

        IEnumerable<string> remaining = Store.QueryEvents(new EventQuery()).Select(platformEvent => platformEvent.Tag!.Epc);
        Assert.Equal(["AA02", "AA03", "AA03"], remaining);
        Assert.Equal(2, Store.PeekOutbox(10).Count);
    }

    [Fact]
    public void TrimDropsTheOldestPendingDeliveries()
    {
        Append(Enumerable.Range(0, 10).Select(second => SampleEvents.Tag(EventTypes.TagEntered, second: second)), deliver: true);

        Assert.Equal(0, Store.TrimOutbox(10));
        Assert.Equal(6, Store.TrimOutbox(4));

        Assert.Equal(SampleEvents.Start.AddSeconds(6), Store.PeekOutbox(10)[0].OccurredAt);
        Assert.Equal(4, Store.GetOutboxStatus().Pending);
    }

    [Fact]
    public void RulesSurviveARestart()
    {
        IgnoreRule rule = Scenario.Rule(new RuleMatch { Epcs = ["AA01"], RssiBelowDbm = -70 }, RuleAction.Allow, RuleMode.Monitor);
        Store.SaveRule(rule);

        IgnoreRule loaded = Assert.Single(_temporary.Reopen().GetRules());

        Assert.Equal((rule.Id, rule.Action, rule.Mode, -70.0), (loaded.Id, loaded.Action, loaded.Mode, loaded.Match.RssiBelowDbm));
        Assert.Equal(["AA01"], loaded.Match.Epcs!);
        Assert.True(Store.DeleteRule(rule.Id));
        Assert.False(Store.DeleteRule(rule.Id));
    }

    [Fact]
    public void DwellBelongsToTheZoneTheTagLeft()
    {
        Append(
        [
            SampleEvents.Tag(EventTypes.TagMoved, zone: "patio") with { PreviousZone = "doca", DwellSeconds = 30 },
            SampleEvents.Tag(EventTypes.TagDeparted, zone: "patio") with { DwellSeconds = 90 }
        ]);

        Assert.Equal([("patio", 90.0), ("doca", 30.0)], Store.Dwells(SampleEvents.Start, 10));
    }

    private void Append(IEnumerable<PlatformEvent> events, bool deliver = false)
    {
        Store.Append(events.ToList(), _ => deliver);
    }
}

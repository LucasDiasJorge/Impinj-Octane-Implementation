using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;

namespace Rfid.Platform.Tests;

/// <summary>Trocar a configuração com o motor em funcionamento.</summary>
public sealed class ReconfigurationTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    [Fact]
    public void RenamingAZoneMovesTheTagWithoutCountingAsMovement()
    {
        Scenario scenario = new();
        scenario.ReadFor(3 * Second, Scenario.SampleEpc);
        scenario.Events.Clear();

        scenario.Events.AddRange(scenario.Engine.Reconfigure(Zones("recepcao", "fora"), scenario.Now));

        PlatformEvent moved = Assert.Single(scenario.Events);
        Assert.Equal((EventTypes.TagMoved, "dentro", "recepcao"), (moved.Type, moved.PreviousZone, moved.Zone));
        Assert.Equal("reconfigured", moved.Reason);
        Assert.Null(moved.DwellSeconds);
        Assert.Null(moved.Flow);

        // Continua a mesma presença: nada de entrada nova, e a próxima troca real conta normalmente.
        scenario.Events.Clear();
        scenario.ReadFor(6 * Second, Scenario.SampleEpc, antenna: 2, rssi: -45);
        PlatformEvent real = Assert.Single(scenario.Events);
        Assert.Equal(("recepcao", "fora"), (real.PreviousZone, real.Zone));
        Assert.NotNull(real.DwellSeconds);
    }

    [Fact]
    public void SameZonesProduceNoEvents()
    {
        Scenario scenario = new();
        scenario.ReadFor(3 * Second, Scenario.SampleEpc);

        Assert.Empty(scenario.Engine.Reconfigure(Zones("dentro", "fora"), scenario.Now));
        Assert.Single(scenario.Engine.GetPresentTags());
    }

    [Fact]
    public void RemovingAReaderClosesItsPresencesAndIgnoresLateReads()
    {
        Scenario scenario = new();
        scenario.ReadFor(3 * Second, Scenario.SampleEpc);
        scenario.Events.Clear();

        scenario.Events.AddRange(scenario.Engine.RemoveReader(Scenario.Reader, scenario.Now));
        scenario.ReadFor(3 * Second, Scenario.SampleEpc);

        Assert.Equal(
            [(EventTypes.ReaderOffline, EventTypes.ReaderRemovedReason), (EventTypes.TagDeparted, "reader-removed")],
            scenario.Events.Select(entry => (entry.Type, entry.Reason)));
        Assert.Empty(scenario.Engine.GetPresentTags());
        Assert.Empty(scenario.Engine.GetReaders());
        Assert.Empty(scenario.Engine.GetAntennas(scenario.Now));
    }

    [Fact]
    public void ADisabledAntennaIsForgotten()
    {
        Scenario scenario = new();
        scenario.ReadFor(2 * Second, Scenario.SampleEpc, antenna: 1);
        scenario.ReadFor(2 * Second, Scenario.SampleEpc, antenna: 2);

        scenario.Engine.RegisterReader(Scenario.Reader, "teste", scenario.Now, antennas: [1]);
        scenario.Read(Scenario.SampleEpc, antenna: 2);

        Assert.Equal([1], scenario.Engine.GetAntennas(scenario.Now).Select(antenna => antenna.Antenna));
    }

    [Fact]
    public void SwitchingToAllowListRemovesTagsWithoutARule()
    {
        Scenario scenario = new();
        scenario.ReadFor(3 * Second, Scenario.SampleEpc);
        scenario.ReadFor(3 * Second, Scenario.Epc(1));
        scenario.Apply(Scenario.Rule(new RuleMatch { EpcPrefix = "30" }, RuleAction.Allow));
        EngineOptions options = Zones("dentro", "fora");
        options.Filter.DefaultAction = RuleAction.Ignore;

        PlatformEvent departed = Assert.Single(scenario.Engine.Reconfigure(options, scenario.Now));

        Assert.Equal((Scenario.Epc(1), "ignored"), (departed.Tag!.Epc, departed.Reason));
        Assert.Equal(Scenario.SampleEpc, Assert.Single(scenario.Engine.GetPresentTags()).Presence.Epc);
    }

    [Fact]
    public void PresenceParametersApplyToTheNextReads()
    {
        Scenario scenario = new();
        EngineOptions options = Zones("dentro", "fora");
        options.Presence.MinReads = 1;
        scenario.Engine.Reconfigure(options, scenario.Now);

        scenario.Read(Scenario.SampleEpc, rssi: -70);

        Assert.Equal([EventTypes.TagEntered], scenario.EventTypes);
    }

    [Fact]
    public void MeterCountsReadsGhostsAndRuleHitsPerHour()
    {
        Scenario scenario = new();
        IgnoreRule rule = Scenario.Rule(new RuleMatch { Epcs = [Scenario.Epc(9)] });
        scenario.Apply(rule);

        scenario.ReadFor(2 * Second, Scenario.SampleEpc);
        scenario.Read(Scenario.Epc(9));
        scenario.Read(Scenario.Epc(5), rssi: -72);
        scenario.Wait(10 * Second);

        MeterReading reading = scenario.Engine.DrainMeter();
        AntennaHour hour = Assert.Single(reading.Antennas);
        Assert.Equal((6, 1, 1, 1), (hour.Reads, hour.Ignored, hour.Sightings, hour.Ghosts));
        Assert.Equal((rule.Id, 1), (Assert.Single(reading.Rules).RuleId, reading.Rules[0].Reads));
        Assert.True(scenario.Engine.DrainMeter().IsEmpty);
    }

    private static EngineOptions Zones(string first, string second)
    {
        return new EngineOptions
        {
            Zones =
            {
                [first] = new ZoneOptions { Sources = [$"{Scenario.Reader}:1"] },
                [second] = new ZoneOptions { Sources = [$"{Scenario.Reader}:2"] }
            },
            Flows = [new FlowOptions { Name = "Expedição", From = first, To = second }]
        };
    }
}

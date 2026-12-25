using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;

namespace Rfid.Platform.Tests;

public sealed class InsightTests
{
    private const string OwnTag = Scenario.SampleEpc;
    private const string FirstTid = "E2801160200000000000AAAA";
    private const string SecondTid = "E2801160200000000000BBBB";

    [Fact]
    public void ParkedTagInTransitZoneSuggestsARuleThatSilencesIt()
    {
        Scenario scenario = new(options => options.Insights.ParasiteAfterMinutes = 1);
        scenario.ReadFor(TimeSpan.FromSeconds(50), OwnTag);
        Assert.Null(scenario.Find(InsightKinds.ParasiteTags));

        scenario.ReadFor(TimeSpan.FromSeconds(20), OwnTag);
        Insight insight = scenario.Find(InsightKinds.ParasiteTags)!;
        Assert.Equal([OwnTag], insight.Finding.SuggestedRule!.Match.Epcs!);

        scenario.Apply(insight.Finding.SuggestedRule with { Id = "regra" });
        scenario.Engine.MarkInsightApplied(insight.Id, scenario.Now);
        scenario.ReadFor(TimeSpan.FromMinutes(3), OwnTag);

        Assert.Null(scenario.Find(InsightKinds.ParasiteTags));
        Assert.Equal(0, scenario.Engine.GetTotals().PresentTags);
    }

    [Fact]
    public void ParkedTagInStorageZoneIsNormal()
    {
        Scenario scenario = new(options =>
        {
            options.Insights.ParasiteAfterMinutes = 1;
            options.Zones["dentro"].Kind = ZoneKind.Storage;
        });

        scenario.ReadFor(TimeSpan.FromMinutes(3), OwnTag);

        Assert.Null(scenario.Find(InsightKinds.ParasiteTags));
    }

    [Fact]
    public void InsightIsAnnouncedOnceAndResolvesItself()
    {
        Scenario scenario = new(options => options.Insights.ParasiteAfterMinutes = 1);
        scenario.ReadFor(TimeSpan.FromSeconds(90), OwnTag);

        scenario.Evaluate();
        scenario.Evaluate();
        Assert.Single(scenario.Events, platformEvent => platformEvent.Type == EventTypes.InsightRaised);

        scenario.Wait(TimeSpan.FromMinutes(5));
        Insight insight = Assert.Single(scenario.Evaluate());
        Assert.Equal(InsightStatus.Resolved, insight.Status);
    }

    [Fact]
    public void DismissedInsightStaysQuiet()
    {
        Scenario scenario = new(options => options.Insights.ParasiteAfterMinutes = 1);
        scenario.ReadFor(TimeSpan.FromSeconds(90), OwnTag);
        scenario.Engine.DismissInsight(scenario.Find(InsightKinds.ParasiteTags)!.Id, scenario.Now);

        scenario.ReadFor(TimeSpan.FromMinutes(2), OwnTag);

        Assert.Null(scenario.Find(InsightKinds.ParasiteTags));
        Assert.Single(scenario.Events, platformEvent => platformEvent.Type == EventTypes.InsightRaised);
    }

    [Fact]
    public void SameEpcInTwoChipsIsFlagged()
    {
        Scenario scenario = new();
        scenario.ReadFor(TimeSpan.FromSeconds(3), OwnTag, tid: FirstTid);
        Assert.Null(scenario.Find(InsightKinds.DuplicateEpc));

        scenario.ReadFor(TimeSpan.FromSeconds(3), OwnTag, tid: SecondTid);

        Insight insight = scenario.Find(InsightKinds.DuplicateEpc)!;
        Assert.Equal(InsightSeverity.Critical, insight.Finding.Severity);
    }

    [Fact]
    public void TidWithoutSerialNumberDoesNotAccuseCloning()
    {
        Scenario scenario = new();

        scenario.ReadFor(TimeSpan.FromSeconds(3), OwnTag, tid: "E2801160");
        scenario.ReadFor(TimeSpan.FromSeconds(3), OwnTag, tid: "E2801170");

        Assert.Null(scenario.Find(InsightKinds.DuplicateEpc));
    }

    [Fact]
    public void GhostReadsSuggestACutoffThatPreservesRealTags()
    {
        Scenario scenario = new();

        for (int number = 0; number < 40; number++)
        {
            scenario.Read(Scenario.Epc(number), rssi: -74 + (number % 4));
            scenario.ReadFor(TimeSpan.FromSeconds(2), Scenario.Epc(1000 + number), rssi: -55);
        }
        scenario.Wait(TimeSpan.FromSeconds(10));

        IgnoreRule rule = scenario.Find(InsightKinds.GhostReads)!.Finding.SuggestedRule!;
        Assert.InRange(rule.Match.RssiBelowDbm!.Value, -72, -60);
        Assert.Equal([1], rule.Match.Antennas!);
    }

    [Fact]
    public void GhostReadsAsStrongAsRealTagsGetNoCutoff()
    {
        Scenario scenario = new();

        for (int number = 0; number < 40; number++)
        {
            scenario.Read(Scenario.Epc(number), rssi: -60);
            scenario.ReadFor(TimeSpan.FromSeconds(2), Scenario.Epc(1000 + number), rssi: -60);
        }
        scenario.Wait(TimeSpan.FromSeconds(10));

        Assert.Null(scenario.Find(InsightKinds.GhostReads)!.Finding.SuggestedRule);
    }

    [Fact]
    public void SilentAntennaIsDetectedOnlyWhileItsNeighbourWorks()
    {
        Scenario scenario = new();
        for (int minute = 0; minute < 20; minute++)
        {
            scenario.ReadFor(TimeSpan.FromSeconds(30), OwnTag, antenna: 1);
            scenario.ReadFor(TimeSpan.FromSeconds(30), OwnTag, antenna: 2);
        }
        Assert.Null(scenario.Find(InsightKinds.AntennaSilent));

        scenario.Wait(TimeSpan.FromMinutes(10));
        Assert.Null(scenario.Find(InsightKinds.AntennaSilent));

        scenario.ReadFor(TimeSpan.FromMinutes(6), OwnTag, antenna: 1);
        Assert.Contains("Antena 2", scenario.Find(InsightKinds.AntennaSilent)!.Finding.Title);
    }

    [Fact]
    public void FallingSignalIsDetected()
    {
        Scenario scenario = new();
        scenario.ReadFor(TimeSpan.FromMinutes(20), OwnTag, rssi: -55);
        Assert.Null(scenario.Find(InsightKinds.AntennaWeak));

        scenario.ReadFor(TimeSpan.FromMinutes(6), OwnTag, rssi: -64);

        Assert.NotNull(scenario.Find(InsightKinds.AntennaWeak));
    }

    [Fact]
    public void FactoryEpcsOnlySuggestARuleWhenTheyAreTheException()
    {
        Scenario exception = new();
        Confirm(exception, Enumerable.Range(0, 3).Select(FactoryEpc));
        Confirm(exception, Enumerable.Range(0, 20).Select(Scenario.Epc));
        Assert.NotNull(exception.Find(InsightKinds.UnprogrammedTags)!.Finding.SuggestedRule);

        // Se quase tudo é EPC de fábrica, a regra ignoraria a operação inteira.
        Scenario operation = new();
        Confirm(operation, Enumerable.Range(0, 20).Select(FactoryEpc));
        Assert.Null(operation.Find(InsightKinds.UnprogrammedTags)!.Finding.SuggestedRule);
    }

    [Fact]
    public void ForeignCompaniesAreSuggestedForIgnoring()
    {
        Scenario scenario = new();
        Confirm(scenario, Enumerable.Range(0, 24).Select(serial => $"3074257BF7194E40{serial:X8}"));
        Assert.Null(scenario.Find(InsightKinds.ForeignTags));

        Confirm(scenario, ["3035E1A48800190000000001"]);

        Assert.Equal(["7891234"], scenario.Find(InsightKinds.ForeignTags)!.Finding.SuggestedRule!.Match.CompanyPrefixes!);
    }

    [Fact]
    public void UnusualVolumeIsComparedWithTheSameHourOfOtherDays()
    {
        DateTimeOffset lastHour = new(2026, 3, 11, 11, 0, 0, TimeSpan.Zero);
        Dictionary<DateTimeOffset, int> history = Enumerable.Range(1, 21)
            .ToDictionary(day => lastHour.AddDays(-day), day => 100 + (day % 5));

        Assert.DoesNotContain(EvaluateVolume(history, lastHour, 108), IsVolume);
        Assert.Contains("acima", EvaluateVolume(history, lastHour, 400).Single(IsVolume).Finding.Title);
        Assert.Contains("abaixo", EvaluateVolume(history, lastHour, 0).Single(IsVolume).Finding.Title);

        Dictionary<DateTimeOffset, int> tooRecent = history.Where(hour => hour.Key > lastHour.AddDays(-4)).ToDictionary();
        Assert.DoesNotContain(EvaluateVolume(tooRecent, lastHour, 400), IsVolume);
    }

    [Fact]
    public void OfflineReaderIsReportedAfterTheTolerance()
    {
        Scenario scenario = new();
        scenario.Engine.SetReaderState(Scenario.Reader, ReaderState.Offline, scenario.Now, "sem rota");
        Assert.Null(scenario.Find(InsightKinds.ReaderOffline));

        scenario.Wait(TimeSpan.FromMinutes(3));

        Assert.NotNull(scenario.Find(InsightKinds.ReaderOffline));
    }

    [Fact]
    public void PreviewShowsTheImpactWithoutApplyingTheRule()
    {
        Scenario scenario = new();
        Confirm(scenario, ["AA01", "AA02", "BB01", "BB02", "BB03"]);

        RulePreview narrow = scenario.Engine.PreviewRule(Scenario.Rule(new RuleMatch { EpcPrefix = "AA" }));
        RulePreview broad = scenario.Engine.PreviewRule(Scenario.Rule(new RuleMatch { Antennas = [1] }));

        Assert.Equal((5, 2, 2), (narrow.TagsAnalyzed, narrow.TagsMatched, narrow.PresentTagsAffected));
        Assert.Null(narrow.Warning);
        Assert.NotNull(broad.Warning);
        Assert.Equal(5, scenario.Engine.GetTotals().PresentTags);
    }

    private static bool IsVolume(Insight insight)
    {
        return insight.Finding.Kind == InsightKinds.VolumeAnomaly;
    }

    private static IReadOnlyList<Insight> EvaluateVolume(
        Dictionary<DateTimeOffset, int> history, DateTimeOffset lastHour, int observed)
    {
        return new Scenario().Evaluate(new ExternalSignals
        {
            LastFullHour = lastHour,
            HourlyEntries = new Dictionary<DateTimeOffset, int>(history) { [lastHour] = observed }
        });
    }

    private static string FactoryEpc(int number)
    {
        return $"E280116020{number:X14}";
    }

    private static void Confirm(Scenario scenario, IEnumerable<string> epcs)
    {
        foreach (string epc in epcs)
        {
            scenario.Read(epc, rssi: -40);
        }
    }
}

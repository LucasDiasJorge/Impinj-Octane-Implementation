using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Tests;

public sealed class IgnoreFilterTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MatchesPrefixLongerThanFourDigits()
    {
        // Com o EPC agrupado do SDK ("E280 1160 ..."), este prefixo nunca casaria.
        Assert.True(IsIgnored(new RuleMatch { EpcPrefix = "E28011" }, "E28011606000020400001234"));
        Assert.True(IsIgnored(new RuleMatch { EpcPrefix = "e280 1160" }, "E28011606000020400001234"));
        Assert.False(IsIgnored(new RuleMatch { EpcPrefix = "E28068" }, "E28011606000020400001234"));
    }

    [Fact]
    public void CombinesConditionsWithAnd()
    {
        RuleMatch match = new() { EpcPrefix = "AA", Antennas = [2], RssiBelowDbm = -70 };

        Assert.True(IsIgnored(match, "AA01", antenna: 2, rssi: -75));
        Assert.False(IsIgnored(match, "AA01", antenna: 1, rssi: -75));
        Assert.False(IsIgnored(match, "AA01", antenna: 2, rssi: -70));
        Assert.False(IsIgnored(match, "AA01", antenna: 2, rssi: null));
        Assert.False(IsIgnored(match, "BB01", antenna: 2, rssi: -75));
    }

    [Fact]
    public void MatchesByListRegexSchemeAndCompany()
    {
        Assert.True(IsIgnored(new RuleMatch { Epcs = ["AA01", "aa 02"] }, "AA02"));
        Assert.True(IsIgnored(new RuleMatch { EpcRegex = "^aa.*2$" }, "AA02"));
        Assert.True(IsIgnored(new RuleMatch { Schemes = [EpcSchemes.Unprogrammed] }, "E28011606000020400001234"));
        Assert.True(IsIgnored(new RuleMatch { CompanyPrefixes = ["0614141"] }, Scenario.SampleEpc));
        Assert.False(IsIgnored(new RuleMatch { CompanyPrefixes = ["7891234"] }, Scenario.SampleEpc));
    }

    [Fact]
    public void AllowRuleWinsOverIgnoreRule()
    {
        IgnoreFilter filter = Filter(
            Scenario.Rule(new RuleMatch { EpcPrefix = "AA" }),
            Scenario.Rule(new RuleMatch { Epcs = ["AA01"] }, RuleAction.Allow));

        Assert.False(filter.Evaluate(Read("AA01"), EpcDecoder.Decode("AA01")).Ignored);
        Assert.True(filter.Evaluate(Read("AA02"), EpcDecoder.Decode("AA02")).Ignored);
    }

    [Fact]
    public void DefaultActionIgnoreTurnsTheFilterIntoAnAllowList()
    {
        IgnoreFilter filter = new(new FilterOptions { DefaultAction = RuleAction.Ignore });
        filter.Load([Scenario.Rule(new RuleMatch { EpcPrefix = "AA" }, RuleAction.Allow)]);

        Assert.False(filter.Evaluate(Read("AA01"), EpcDecoder.Decode("AA01")).Ignored);
        Assert.True(filter.Evaluate(Read("BB01"), EpcDecoder.Decode("BB01")).Ignored);
    }

    [Fact]
    public void MonitorModeOnlyCounts()
    {
        IgnoreRule rule = Scenario.Rule(new RuleMatch { EpcPrefix = "AA" }, mode: RuleMode.Monitor);
        IgnoreFilter filter = Filter(rule);

        Assert.False(filter.Evaluate(Read("AA01"), EpcDecoder.Decode("AA01")).Ignored);
        Assert.Equal(1, filter.GetHits(rule.Id).Reads);
        Assert.Equal("AA01", filter.GetHits(rule.Id).LastEpc);
    }

    [Fact]
    public void DisabledAndExpiredRulesDoNothing()
    {
        IgnoreRule rule = Scenario.Rule(new RuleMatch { EpcPrefix = "AA" });

        Assert.False(Filter(rule with { Enabled = false }).Evaluate(Read("AA01"), EpcDecoder.Decode("AA01")).Ignored);
        Assert.False(Filter(rule with { ExpiresAt = Now }).Evaluate(Read("AA01"), EpcDecoder.Decode("AA01")).Ignored);
        Assert.True(Filter(rule with { ExpiresAt = Now.AddMinutes(1) }).Evaluate(Read("AA01"), EpcDecoder.Decode("AA01")).Ignored);
    }

    [Fact]
    public void KeepsHitCountersWhenRulesAreReloaded()
    {
        IgnoreRule rule = Scenario.Rule(new RuleMatch { EpcPrefix = "AA" });
        IgnoreFilter filter = Filter(rule);
        filter.Evaluate(Read("AA01"), EpcDecoder.Decode("AA01"));

        filter.Load([rule, Scenario.Rule(new RuleMatch { EpcPrefix = "BB" })]);

        Assert.Equal(1, filter.GetHits(rule.Id).Reads);
    }

    [Fact]
    public void RejectsRulesThatWouldMisbehave()
    {
        Assert.NotEmpty(RuleValidator.Validate(Scenario.Rule(new RuleMatch())));
        Assert.NotEmpty(RuleValidator.Validate(Scenario.Rule(new RuleMatch { EpcPrefix = "XYZ" })));
        Assert.NotEmpty(RuleValidator.Validate(Scenario.Rule(new RuleMatch { EpcRegex = "(" })));
        Assert.NotEmpty(RuleValidator.Validate(Scenario.Rule(new RuleMatch { EpcRegex = @"(A)\1" })));
        Assert.NotEmpty(RuleValidator.Validate(Scenario.Rule(new RuleMatch { RssiBelowDbm = 5 })));
        Assert.NotEmpty(RuleValidator.Validate(Scenario.Rule(new RuleMatch { Schemes = ["inventado"] })));
        Assert.Empty(RuleValidator.Validate(Scenario.Rule(new RuleMatch { EpcPrefix = "E280 11" })));
    }

    private static bool IsIgnored(RuleMatch match, string epc, int antenna = 1, double? rssi = -60)
    {
        return Filter(Scenario.Rule(match)).Evaluate(Read(epc, antenna, rssi), EpcDecoder.Decode(epc)).Ignored;
    }

    private static IgnoreFilter Filter(params IgnoreRule[] rules)
    {
        IgnoreFilter filter = new(new FilterOptions());
        filter.Load(rules);
        return filter;
    }

    private static TagRead Read(string epc, int antenna = 1, double? rssi = -60)
    {
        return new TagRead { ReaderId = "leitor", Epc = epc, Antenna = antenna, RssiDbm = rssi, ReceivedAt = Now };
    }
}

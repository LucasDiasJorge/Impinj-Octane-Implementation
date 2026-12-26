using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;

namespace Rfid.Platform.Tests;

/// <summary>Motor com relógio controlado pelo teste.</summary>
internal sealed class Scenario
{
    public const string Reader = "portal";

    /// <summary>SGTIN-96 do prefixo 0614141, exemplo do GS1 Tag Data Standard.</summary>
    public const string SampleEpc = "3074257BF7194E4000001A85";

    public Scenario(Action<EngineOptions>? configure = null)
    {
        EngineOptions options = new()
        {
            Zones =
            {
                ["dentro"] = new ZoneOptions { Sources = [$"{Reader}:1"] },
                ["fora"] = new ZoneOptions { Sources = [$"{Reader}:2"] }
            },
            Flows = [new FlowOptions { Name = "Expedição", From = "dentro", To = "fora" }]
        };
        configure?.Invoke(options);

        Engine = new PlatformEngine(options, Now);
        Engine.RegisterReader(Reader, "teste", Now);
        Engine.SetReaderState(Reader, ReaderState.Online, Now);
    }

    public PlatformEngine Engine { get; }
    public DateTimeOffset Now { get; private set; } = new(2026, 3, 11, 12, 0, 0, TimeSpan.Zero);
    public List<PlatformEvent> Events { get; } = [];

    public IEnumerable<string> EventTypes => Events.Select(platformEvent => platformEvent.Type);

    public void Read(string epc, int antenna = 1, double? rssi = -60, string? tid = null)
    {
        Events.AddRange(Engine.Ingest(new TagRead
        {
            ReaderId = Reader,
            Epc = epc,
            Tid = tid,
            Antenna = antenna,
            RssiDbm = rssi,
            ReceivedAt = Now
        }));
    }

    /// <summary>Lê a tag repetidamente, como um leitor em DualTarget faria.</summary>
    public void ReadFor(TimeSpan duration, string epc, int antenna = 1, double? rssi = -60, string? tid = null, double everySeconds = 0.5)
    {
        for (DateTimeOffset end = Now + duration; Now < end;)
        {
            Read(epc, antenna, rssi, tid);
            Wait(TimeSpan.FromSeconds(everySeconds));
        }
    }

    public void Wait(TimeSpan duration)
    {
        Now += duration;
        Events.AddRange(Engine.Tick(Now));
    }

    public IReadOnlyList<Insight> Evaluate(ExternalSignals? external = null)
    {
        Events.AddRange(Engine.EvaluateInsights(external ?? new ExternalSignals(), Now).Events);
        return Engine.GetInsights();
    }

    public Insight? Find(string kind)
    {
        return Evaluate().FirstOrDefault(insight => insight.Finding.Kind == kind && insight.Status == InsightStatus.Active);
    }

    public void Apply(params IgnoreRule[] rules)
    {
        Events.AddRange(Engine.LoadRules(rules, Now));
    }

    public static IgnoreRule Rule(RuleMatch match, RuleAction action = RuleAction.Ignore, RuleMode mode = RuleMode.Enforce)
    {
        return new IgnoreRule { Id = Guid.NewGuid().ToString("N"), Name = "teste", Action = action, Mode = mode, Match = match };
    }

    /// <summary>EPC proprietário único, que não decodifica como GS1.</summary>
    public static string Epc(int number)
    {
        return $"AA{number:X22}";
    }
}

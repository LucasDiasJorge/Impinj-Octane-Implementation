using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Edges;

namespace Rfid.Platform.Host.Api;

public sealed record EventPage(IReadOnlyList<PlatformEvent> Events, long NextCursor, bool HasMore);

public sealed record RuleView(IgnoreRule Rule, RuleHits Hits);

/// <summary>Campos que o cliente define ao criar ou alterar uma regra.</summary>
public sealed record RuleInput
{
    public string Name { get; init; } = string.Empty;
    public RuleAction Action { get; init; } = RuleAction.Ignore;
    public RuleMode Mode { get; init; } = RuleMode.Enforce;
    public bool Enabled { get; init; } = true;
    public DateTimeOffset? ExpiresAt { get; init; }
    public string? Note { get; init; }
    public RuleMatch? Match { get; init; }

    public IgnoreRule ToRule()
    {
        return new IgnoreRule
        {
            Name = Name.Trim(),
            Action = Action,
            Mode = Mode,
            Enabled = Enabled,
            ExpiresAt = ExpiresAt,
            Note = Note,
            Match = Match ?? new RuleMatch()
        };
    }
}

public sealed record Overview
{
    public required string Site { get; init; }
    public required DateTimeOffset Now { get; init; }
    public required EngineTotals Totals { get; init; }
    public required long DroppedReads { get; init; }
    public required IReadOnlyDictionary<string, int> EventsLast24Hours { get; init; }
    public required TrafficSeries Traffic { get; init; }
    public required IReadOnlyList<ReaderStatus> Readers { get; init; }

    /// <summary>Um por leitor remoto.</summary>
    public required IReadOnlyList<EdgeView> Edges { get; init; }

    public required IReadOnlyList<AntennaHealth> Antennas { get; init; }
    public required DeliveryStatus Delivery { get; init; }
}

public sealed record Analytics
{
    public required int Hours { get; init; }
    public required int Entries { get; init; }
    public required IReadOnlyList<HourCount> EntriesByHour { get; init; }
    public required HourCount? PeakHour { get; init; }
    public required IReadOnlyList<ZoneActivity> Zones { get; init; }
    public required IReadOnlyList<FlowActivity> Flows { get; init; }
}

public sealed record HourCount(DateTimeOffset Hour, int Entries);

public sealed record ZoneActivity(string Zone, int Arrivals, double? MedianDwellSeconds, double? P90DwellSeconds);

public sealed record FlowActivity(string Flow, int Count);

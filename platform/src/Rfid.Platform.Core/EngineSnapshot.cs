using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;

namespace Rfid.Platform.Core;

/// <summary>Contadores desde que o processo iniciou.</summary>
public sealed record EngineTotals
{
    public required DateTimeOffset StartedAt { get; init; }
    public required long Reads { get; init; }
    public required long IgnoredReads { get; init; }
    public required long TagEvents { get; init; }
    public required long GhostTags { get; init; }
    public required int PresentTags { get; init; }

    /// <summary>Leituras perdidas por excesso de tags em memória.</summary>
    public required long OverflowReads { get; init; }

    /// <summary>Fração das leituras brutas que não precisou virar evento.</summary>
    public double NoiseReduction => Reads == 0 ? 0 : Math.Max(0, 1 - ((double)TagEvents / Reads));
}

public sealed record TrafficSeries(double BucketSeconds, IReadOnlyList<TrafficPoint> Points);

public sealed record AntennaHealth
{
    public required string ReaderId { get; init; }
    public required int Antenna { get; init; }
    public required string Zone { get; init; }
    public required int Reads { get; init; }
    public required double IgnoredShare { get; init; }
    public required double? MeanRssiDbm { get; init; }
    public required double? GhostRatio { get; init; }
    public required DateTimeOffset LastReadAt { get; init; }
    public required IReadOnlyList<int> Trend { get; init; }
}

public sealed record TagView(PresentTag Presence, TagIdentity Identity, string? Chip);

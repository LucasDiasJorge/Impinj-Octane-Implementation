using Rfid.Platform.Core.Filtering;

namespace Rfid.Platform.Core.Insights;

public enum InsightSeverity
{
    Info,
    Warning,
    Critical
}

public enum InsightStatus
{
    Active,

    /// <summary>A condição deixou de existir.</summary>
    Resolved,

    /// <summary>O usuário pediu para não ver.</summary>
    Dismissed,

    /// <summary>A regra sugerida foi aceita.</summary>
    Applied
}

public static class InsightKinds
{
    public const string ParasiteTags = "parasite-tags";
    public const string ForeignTags = "foreign-tags";
    public const string UnprogrammedTags = "unprogrammed-tags";
    public const string GhostReads = "ghost-reads";
    public const string DuplicateEpc = "duplicate-epc";
    public const string UnstableTags = "unstable-tags";
    public const string AntennaSilent = "antenna-silent";
    public const string AntennaWeak = "antenna-weak";
    public const string ReaderOffline = "reader-offline";
    public const string ClockSkew = "clock-skew";
    public const string DeliveryFailing = "delivery-failing";
    public const string DeliveryRejected = "delivery-rejected";
    public const string VolumeAnomaly = "volume-anomaly";
}

/// <summary>O que um detector encontrou nesta avaliação.</summary>
public sealed record Finding
{
    /// <summary>Identidade estável: o mesmo problema gera sempre a mesma chave.</summary>
    public required string Key { get; init; }

    public required string Kind { get; init; }
    public required InsightSeverity Severity { get; init; }
    public required string Title { get; init; }
    public required string Message { get; init; }
    public required string Recommendation { get; init; }
    public IReadOnlyDictionary<string, object?> Evidence { get; init; } = new Dictionary<string, object?>();
    public IgnoreRule? SuggestedRule { get; init; }
}

public sealed record Insight
{
    public required string Id { get; init; }
    public required Finding Finding { get; init; }
    public InsightStatus Status { get; init; } = InsightStatus.Active;
    public required DateTimeOffset RaisedAt { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset? DismissedUntil { get; init; }

    /// <summary>Quantas vezes o problema voltou depois de resolvido.</summary>
    public int Recurrences { get; init; }
}

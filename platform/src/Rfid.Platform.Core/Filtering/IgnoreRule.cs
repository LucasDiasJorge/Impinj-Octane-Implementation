using System.Text.Json.Serialization;

namespace Rfid.Platform.Core.Filtering;

public enum RuleAction
{
    /// <summary>Descarta a leitura.</summary>
    Ignore,

    /// <summary>Exceção: deixa passar mesmo que outra regra ignore.</summary>
    Allow
}

public enum RuleMode
{
    Enforce,

    /// <summary>Só conta o que casaria, sem descartar nada. Serve para testar em produção.</summary>
    Monitor
}

/// <summary>
/// Regra do filtro de ignore.
/// </summary>
public sealed record IgnoreRule
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public RuleAction Action { get; init; } = RuleAction.Ignore;
    public RuleMode Mode { get; init; } = RuleMode.Enforce;
    public bool Enabled { get; init; } = true;
    public DateTimeOffset? ExpiresAt { get; init; }
    public RuleMatch Match { get; init; } = new();
    public string? Note { get; init; }

    /// <summary>"manual" ou "insight:{id}", quando nasceu de uma sugestão da plataforma.</summary>
    public string Origin { get; init; } = "manual";

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Condições de uma regra. As preenchidas são combinadas com E; dentro de uma
/// lista, basta um valor casar.
/// </summary>
public sealed record RuleMatch
{
    public IReadOnlyList<string>? Epcs { get; init; }
    public string? EpcPrefix { get; init; }
    public string? EpcRegex { get; init; }
    public string? TidPrefix { get; init; }
    public IReadOnlyList<string>? CompanyPrefixes { get; init; }
    public IReadOnlyList<string>? Schemes { get; init; }
    public IReadOnlyList<string>? ReaderIds { get; init; }
    public IReadOnlyList<int>? Antennas { get; init; }
    public double? RssiBelowDbm { get; init; }

    [JsonIgnore]
    public bool IsEmpty =>
        Epcs is not { Count: > 0 }
        && string.IsNullOrWhiteSpace(EpcPrefix)
        && string.IsNullOrWhiteSpace(EpcRegex)
        && string.IsNullOrWhiteSpace(TidPrefix)
        && CompanyPrefixes is not { Count: > 0 }
        && Schemes is not { Count: > 0 }
        && ReaderIds is not { Count: > 0 }
        && Antennas is not { Count: > 0 }
        && RssiBelowDbm is null;
}

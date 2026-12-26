namespace Rfid.Platform.Core.Presence;

public enum TransitionKind
{
    Entered,
    Moved,
    Departed,

    /// <summary>Tag vista de relance e nunca confirmada. Não vira evento; alimenta os insights.</summary>
    GhostDiscarded
}

public sealed record TagTransition(
    TransitionKind Kind,
    PresentTag Tag,
    DateTimeOffset OccurredAt,
    string? PreviousZone = null,
    double? DwellSeconds = null,
    string? Reason = null,
    bool Flapped = false);

/// <summary>Retrato imutável de uma tag rastreada.</summary>
public sealed record PresentTag
{
    public required string Epc { get; init; }
    public string? Tid { get; init; }
    public required string Zone { get; init; }
    public required string ReaderId { get; init; }
    public int Antenna { get; init; }
    public required DateTimeOffset EnteredAt { get; init; }
    public required DateTimeOffset ZoneSince { get; init; }
    public required DateTimeOffset LastSeen { get; init; }
    public int ReadCount { get; init; }
    public double? RssiDbm { get; init; }

    /// <summary>Quanto tempo sem leitura até a plataforma declarar a saída desta tag.</summary>
    public double TimeoutSeconds { get; init; }

    public double Confidence { get; init; }
}

/// <summary>Presença recuperada do log de eventos após um reinício.</summary>
public sealed record RestoredPresence(
    string Epc,
    string? Tid,
    string Zone,
    string ReaderId,
    int Antenna,
    DateTimeOffset EnteredAt,
    DateTimeOffset ZoneSince,
    DateTimeOffset LastSeen);

using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;

namespace Rfid.Platform.Core.Insights;

public enum ReaderState
{
    Connecting,
    Online,
    Offline
}

public sealed record ReaderStatus
{
    public required string Id { get; init; }
    public required string Source { get; init; }

    /// <summary>Lido por um edge, que envia as leituras pela rede.</summary>
    public bool Remote { get; init; }

    public ReaderState State { get; init; } = ReaderState.Connecting;
    public DateTimeOffset Since { get; init; }
    public DateTimeOffset? LastReadAt { get; init; }
    public string? LastError { get; init; }

    /// <summary>Relógio da plataforma menos o do leitor; positivo quando o leitor está atrasado.</summary>
    public double? ClockSkewSeconds { get; init; }
}

public sealed record DeliveryStatus
{
    public bool Enabled { get; init; }
    public int Pending { get; init; }
    public int Rejected { get; init; }
    public long Delivered { get; init; }
    public int ConsecutiveFailures { get; init; }
    public DateTimeOffset? OldestPendingAt { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public DateTimeOffset? NextAttemptAt { get; init; }
    public string? LastError { get; init; }

    /// <summary>Eventos descartados porque a fila passou do teto configurado.</summary>
    public long Dropped { get; init; }
}

/// <summary>Dados que vivem fora do motor e alimentam detectores.</summary>
public sealed record ExternalSignals
{
    public DeliveryStatus Delivery { get; init; } = new();

    /// <summary>Última hora completa coberta por <see cref="HourlyEntries"/>.</summary>
    public DateTimeOffset LastFullHour { get; init; }

    /// <summary>Entradas de tag por hora cheia (UTC).</summary>
    public IReadOnlyDictionary<DateTimeOffset, int> HourlyEntries { get; init; } =
        new Dictionary<DateTimeOffset, int>();
}

internal sealed record InsightContext
{
    public required DateTimeOffset Now { get; init; }
    public required InsightOptions Options { get; init; }
    public required ZoneMap Zones { get; init; }
    public required IReadOnlyList<PresentTag> Present { get; init; }
    public required IReadOnlyCollection<LedgerEntry> Ledger { get; init; }
    public required IReadOnlyCollection<AntennaMonitor> Antennas { get; init; }
    public required IReadOnlyCollection<ReaderStatus> Readers { get; init; }
    public required ExternalSignals External { get; init; }

    public bool IsOnline(string readerId)
    {
        return Readers.Any(reader => reader.Id == readerId && reader.State == ReaderState.Online);
    }
}

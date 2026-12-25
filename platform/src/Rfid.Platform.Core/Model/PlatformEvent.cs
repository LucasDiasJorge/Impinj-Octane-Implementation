using Rfid.Platform.Core.Epc;

namespace Rfid.Platform.Core.Model;

public static class EventTypes
{
    public const string TagEntered = "tag.entered";
    public const string TagMoved = "tag.moved";
    public const string TagDeparted = "tag.departed";
    public const string ReaderOnline = "reader.online";
    public const string ReaderOffline = "reader.offline";
    public const string InsightRaised = "insight.raised";

    public static readonly IReadOnlyList<string> All =
        [TagEntered, TagMoved, TagDeparted, ReaderOnline, ReaderOffline, InsightRaised];

    /// <summary>
    /// Motivo do <see cref="ReaderOffline"/> de um leitor tirado da configuração. Não é uma queda:
    /// daí em diante ninguém espera que ele responda.
    /// </summary>
    public const string ReaderRemovedReason = "leitor removido da configuração";
}

/// <summary>
/// Evento de negócio publicado pela plataforma. É o contrato entregue à API externa.
/// </summary>
public sealed record PlatformEvent
{
    /// <summary>Posição no log de eventos; serve de cursor para a API de consulta.</summary>
    public long Sequence { get; init; }

    /// <summary>Identificador único. O consumidor deve deduplicar por ele.</summary>
    public string Id { get; init; } = Guid.CreateVersion7().ToString("N");

    public required string Type { get; init; }

    /// <summary>Quando o fato aconteceu (na saída, é a última leitura da tag).</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>Quando a plataforma concluiu que o fato aconteceu.</summary>
    public required DateTimeOffset RecordedAt { get; init; }

    public TagIdentity? Tag { get; init; }
    public string? Tid { get; init; }
    public string? ReaderId { get; init; }
    public int? Antenna { get; init; }
    public string? Zone { get; init; }
    public string? PreviousZone { get; init; }

    /// <summary>Nome do fluxo de negócio, quando a transição casa com um configurado.</summary>
    public string? Flow { get; init; }

    public double? RssiDbm { get; init; }
    public int? ReadCount { get; init; }

    /// <summary>Permanência na zona que a tag deixou (só em moved e departed).</summary>
    public double? DwellSeconds { get; init; }

    /// <summary>Início da presença atual; <c>OccurredAt - EnteredAt</c> dá a permanência total.</summary>
    public DateTimeOffset? EnteredAt { get; init; }

    /// <summary>De 0 a 1: quão sólida é a evidência de rádio por trás do evento.</summary>
    public double? Confidence { get; init; }

    public string? Reason { get; init; }
    public InsightSummary? Insight { get; init; }
}

public sealed record InsightSummary(string Id, string Kind, string Severity, string Title, string Message);

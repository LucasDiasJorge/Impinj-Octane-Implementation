using Rfid.Platform.Core;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Configuration;

/// <summary>
/// Seção "Platform" da configuração. Herda as opções do motor (Filter, Presence, Insights, Zones, Flows).
/// </summary>
public sealed class PlatformOptions : EngineOptions
{
    public const string SectionName = "Platform";

    /// <summary>Nome da instalação; vai em cada entrega para a API externa.</summary>
    public string Site { get; set; } = "default";

    public ApiOptions Api { get; set; } = new();
    public StorageOptions Storage { get; set; } = new();
    public DeliveryOptions Delivery { get; set; } = new();

    /// <summary>Leitores por identificador.</summary>
    public Dictionary<string, ReaderOptions> Readers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ApiOptions
{
    /// <summary>Sem chave, a API só atende chamadas da própria máquina.</summary>
    public string? Key { get; set; }
}

public sealed class StorageOptions
{
    public string Path { get; set; } = "data/platform.db";
    public int RetentionDays { get; set; } = 30;
}

public enum DeliveryFormat
{
    /// <summary>Lote de eventos completos.</summary>
    Events,

    /// <summary>Mesmo corpo que o projeto structured envia hoje: { data: [{ epc, antenna, timestamp }] }.</summary>
    Legacy
}

public sealed class DeliveryOptions
{
    /// <summary>Pausa a entrega sem perder o endereço. Eventos gerados durante a pausa não entram na fila.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Endereço da API externa. Vazio desliga a entrega.</summary>
    public string? Url { get; set; }

    public DeliveryFormat Format { get; set; } = DeliveryFormat.Events;

    /// <summary>Tipos de evento enviados. Vazio usa os três eventos de tag.</summary>
    public string[] EventTypes { get; set; } = [];

    /// <summary>Cabeçalhos extras, como Authorization ou X-API-KEY.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>Segredo para assinar cada entrega com HMAC-SHA256.</summary>
    public string? SigningSecret { get; set; }

    public int BatchSize { get; set; } = 100;
    public int TimeoutSeconds { get; set; } = 15;
    public int MaxBackoffSeconds { get; set; } = 300;

    /// <summary>Teto da fila em disco. Acima disso os eventos mais antigos são descartados.</summary>
    public int MaxPending { get; set; } = 200_000;

    public bool IsEnabled => Enabled && !string.IsNullOrWhiteSpace(Url);

    public bool ShouldDeliver(PlatformEvent platformEvent)
    {
        if (!IsEnabled)
        {
            return false;
        }

        if (Format == DeliveryFormat.Legacy)
        {
            // O contrato antigo só sabe dizer "li esta tag".
            return platformEvent.Type is Core.Model.EventTypes.TagEntered or Core.Model.EventTypes.TagMoved;
        }

        return EventTypes.Length == 0
            ? platformEvent.Tag is not null
            : EventTypes.Contains(platformEvent.Type);
    }
}

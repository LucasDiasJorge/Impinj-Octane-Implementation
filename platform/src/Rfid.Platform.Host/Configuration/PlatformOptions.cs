using System.Text.Json.Serialization;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Model;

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

public enum ReaderSourceType
{
    Octane,
    Simulator
}

public sealed class ReaderOptions
{
    public ReaderSourceType Type { get; set; } = ReaderSourceType.Octane;
    public string Hostname { get; set; } = string.Empty;

    /// <summary>Antenas ligadas. Vazio liga só a 1.</summary>
    public int[] Antennas { get; set; } = [];

    public double TxPowerDbm { get; set; } = 24;

    /// <summary>Potência específica por antena, quando difere de <see cref="TxPowerDbm"/>.</summary>
    public Dictionary<string, double> AntennaPowerDbm { get; set; } = [];

    /// <summary>Vazio usa a sensibilidade máxima do leitor.</summary>
    public double? RxSensitivityDbm { get; set; }

    /// <summary>
    /// DualTarget mantém a tag respondendo enquanto está no campo, que é do que a detecção
    /// de presença precisa. Com SingleTarget a tag cala após a primeira leitura.
    /// </summary>
    public string SearchMode { get; set; } = "DualTarget";

    public ushort Session { get; set; } = 1;

    /// <summary>Lê o TID junto com o EPC. Necessário para detectar EPC repetido em chips diferentes.</summary>
    public bool FastId { get; set; } = true;

    public SimulatorOptions Simulator { get; set; } = new();

    [JsonIgnore]
    public IReadOnlyList<int> EnabledAntennas => Antennas.Length == 0 ? [1] : Antennas;
}

public sealed class SimulatorOptions
{
    public int Seed { get; set; } = 42;

    /// <summary>Tags que atravessam as antenas, da primeira para a última ou no sentido contrário.</summary>
    public double TransitsPerMinute { get; set; }

    /// <summary>Tags paradas, distribuídas entre as antenas.</summary>
    public int StaticTags { get; set; }

    /// <summary>Tags distantes, vistas de relance pela última antena.</summary>
    public double GhostsPerMinute { get; set; }

    /// <summary>Antena que para de ler depois de <see cref="FailAfterSeconds"/>. Zero desliga.</summary>
    public int FailingAntenna { get; set; }

    public double FailAfterSeconds { get; set; }
}

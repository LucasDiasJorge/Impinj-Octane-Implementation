using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Settings;

/// <summary>As partes da configuração que o painel altera, cada uma salva por inteiro.</summary>
public static class SettingsSections
{
    public const string General = "general";
    public const string Readers = "readers";
    public const string Zones = "zones";
    public const string Presence = "presence";
    public const string Filter = "filter";
    public const string Insights = "insights";
    public const string Delivery = "delivery";

    public static readonly IReadOnlyList<string> All = [General, Readers, Zones, Presence, Filter, Insights, Delivery];
}

public sealed record GeneralSettings
{
    public string Site { get; init; } = string.Empty;
    public int RetentionDays { get; init; }
}

public sealed record ZoneSettings
{
    public Dictionary<string, ZoneOptions> Zones { get; init; } = [];
    public List<FlowOptions> Flows { get; init; } = [];
}

/// <summary>
/// Campos comuns da entrega. Segredos têm tratamento próprio: entram, mas nunca saem pela API.
/// </summary>
public abstract record DeliverySettings
{
    public bool Enabled { get; init; } = true;
    public string? Url { get; init; }
    public DeliveryFormat Format { get; init; } = DeliveryFormat.Events;
    public string[] EventTypes { get; init; } = [];
    public int BatchSize { get; init; } = 100;
    public int TimeoutSeconds { get; init; } = 15;
    public int MaxBackoffSeconds { get; init; } = 300;
    public int MaxPending { get; init; } = 200_000;
}

/// <summary>O que o painel envia. Valor nulo em um segredo quer dizer "mantenha o atual".</summary>
public sealed record DeliveryInput : DeliverySettings
{
    public List<HeaderInput> Headers { get; init; } = [];

    /// <summary>Nulo mantém o atual; texto vazio desliga a assinatura.</summary>
    public string? SigningSecret { get; init; }
}

public sealed record HeaderInput
{
    public string Name { get; init; } = string.Empty;
    public string? Value { get; init; }
}

/// <summary>O que a API devolve: diz quais segredos existem, sem os valores.</summary>
public sealed record DeliveryView : DeliverySettings
{
    public required IReadOnlyList<string> HeaderNames { get; init; }
    public required bool HasSigningSecret { get; init; }
}

/// <summary>
/// O que fica no banco. Segredo nulo é herdado do arquivo, e assim trocar a variável de
/// ambiente continua valendo.
/// </summary>
public sealed record StoredDelivery : DeliverySettings
{
    public Dictionary<string, string?> Headers { get; init; } = [];
    public string? SigningSecret { get; init; }
}

/// <summary>De onde vem cada seção: do arquivo ou do painel.</summary>
public sealed record SectionOrigin(bool FromPanel, DateTimeOffset? UpdatedAt);

public sealed record SettingsChoices(IReadOnlyList<string> SearchModes, IReadOnlyList<string> EventTypes);

/// <summary>Dados do serviço, que só mudam pelo arquivo de configuração.</summary>
public sealed record SystemInfo
{
    public required string Version { get; init; }
    public required string Runtime { get; init; }
    public required string Environment { get; init; }
    public required string DatabasePath { get; init; }
    public required long DatabaseBytes { get; init; }
    public required bool HasApiKey { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
}

public sealed record SettingsView
{
    public required IReadOnlyDictionary<string, SectionOrigin> Origins { get; init; }
    public required GeneralSettings General { get; init; }
    public required IReadOnlyDictionary<string, ReaderOptions> Readers { get; init; }
    public required ZoneSettings Zones { get; init; }
    public required PresenceOptions Presence { get; init; }
    public required FilterOptions Filter { get; init; }
    public required InsightOptions Insights { get; init; }
    public required DeliveryView Delivery { get; init; }
    public required SettingsChoices Choices { get; init; }
    public required SystemInfo System { get; init; }

    /// <summary>Valores de fábrica, para o painel mostrar o que foi mudado.</summary>
    public required SettingsDefaults Defaults { get; init; }
}

public sealed record SettingsDefaults(PresenceOptions Presence, InsightOptions Insights, ReaderOptions Reader);

using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Settings;

/// <summary>
/// Junta o arquivo com o que foi salvo pelo painel. A seção salva substitui a do arquivo por
/// inteiro: mesclar listas e dicionários faria um leitor removido no painel voltar sozinho.
/// </summary>
internal static class SettingsComposer
{
    public static PlatformOptions Compose(PlatformOptions file, IEnumerable<StoredSection> sections)
    {
        PlatformOptions options = new()
        {
            Site = file.Site,
            Api = file.Api,
            Storage = file.Storage,
            Delivery = file.Delivery,
            Readers = file.Readers,
            Zones = file.Zones,
            Flows = file.Flows,
            Presence = file.Presence,
            Filter = file.Filter,
            Insights = file.Insights
        };

        foreach (StoredSection section in sections)
        {
            Apply(options, file, section);
        }

        return options;
    }

    /// <summary>
    /// Versão para a partida: uma seção salva que não serve mais (por exemplo, depois de editar o
    /// arquivo) é deixada de lado com um aviso. O serviço sempre sobe, e o painel permite corrigir.
    /// </summary>
    public static PlatformOptions ComposeSafely(PlatformOptions file, IEnumerable<StoredSection> sections, ILogger logger)
    {
        List<StoredSection> accepted = [];
        PlatformOptions options = file;

        foreach (StoredSection section in sections)
        {
            try
            {
                PlatformOptions candidate = Compose(file, [.. accepted, section]);
                IReadOnlyList<OptionsError> errors = OptionsCheck.Check(candidate);

                if (errors.Count > 0)
                {
                    logger.LogError("Configuração '{Section}' salva pelo painel ignorada: {Field}: {Message}",
                        section.Section, errors[0].Field, errors[0].Message);
                    continue;
                }

                accepted.Add(section);
                options = candidate;
            }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or ArgumentException)
            {
                logger.LogError(exception, "Configuração '{Section}' salva pelo painel está ilegível e foi ignorada.", section.Section);
            }
        }

        return options;
    }

    /// <summary>Mesmo protocolo, servidor e porta. Credenciais de um endereço nunca seguem para outro.</summary>
    public static bool IsSameOrigin(string? left, string? right)
    {
        return Uri.TryCreate(left, UriKind.Absolute, out Uri? first)
            && Uri.TryCreate(right, UriKind.Absolute, out Uri? second)
            && Uri.Compare(first, second, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    public static DeliveryOptions ToOptions(StoredDelivery stored, DeliveryOptions file)
    {
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        bool mayInherit = IsSameOrigin(stored.Url, file.Url);

        foreach ((string name, string? value) in stored.Headers)
        {
            string? effective = value ?? (mayInherit ? FindHeader(file, name) : null);

            if (effective is not null)
            {
                headers[name] = effective;
            }
        }

        return new DeliveryOptions
        {
            Enabled = stored.Enabled,
            Url = stored.Url,
            Format = stored.Format,
            EventTypes = stored.EventTypes,
            Headers = headers,
            SigningSecret = stored.SigningSecret ?? file.SigningSecret,
            BatchSize = stored.BatchSize,
            TimeoutSeconds = stored.TimeoutSeconds,
            MaxBackoffSeconds = stored.MaxBackoffSeconds,
            MaxPending = stored.MaxPending
        };
    }

    public static string? FindHeader(DeliveryOptions delivery, string name)
    {
        return delivery.Headers.FirstOrDefault(header => header.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    private static void Apply(PlatformOptions options, PlatformOptions file, StoredSection section)
    {
        switch (section.Section)
        {
            case SettingsSections.General:
                GeneralSettings general = PlatformJson.Deserialize<GeneralSettings>(section.Payload);
                options.Site = general.Site;
                options.Storage = new StorageOptions { Path = file.Storage.Path, RetentionDays = general.RetentionDays };
                break;

            case SettingsSections.Readers:
                options.Readers = IgnoringCase(PlatformJson.Deserialize<Dictionary<string, ReaderOptions>>(section.Payload));
                break;

            case SettingsSections.Zones:
                ZoneSettings zones = PlatformJson.Deserialize<ZoneSettings>(section.Payload);
                options.Zones = IgnoringCase(zones.Zones);
                options.Flows = zones.Flows;
                break;

            case SettingsSections.Presence:
                options.Presence = PlatformJson.Deserialize<PresenceOptions>(section.Payload);
                break;

            case SettingsSections.Filter:
                options.Filter = PlatformJson.Deserialize<FilterOptions>(section.Payload);
                break;

            case SettingsSections.Insights:
                options.Insights = PlatformJson.Deserialize<InsightOptions>(section.Payload);
                break;

            case SettingsSections.Delivery:
                options.Delivery = ToOptions(PlatformJson.Deserialize<StoredDelivery>(section.Payload), file.Delivery);
                break;
        }
    }

    private static Dictionary<string, T> IgnoringCase<T>(Dictionary<string, T> items)
    {
        return new Dictionary<string, T>(items, StringComparer.OrdinalIgnoreCase);
    }
}

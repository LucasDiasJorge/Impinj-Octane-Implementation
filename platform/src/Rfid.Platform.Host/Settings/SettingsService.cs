using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Impinj.OctaneSdk;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Host.Readers;
using Rfid.Platform.Host.Storage;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Settings;

/// <summary>
/// Altera a configuração com o serviço em funcionamento: valida, grava e aplica no motor,
/// nos leitores e na entrega, sem reiniciar.
/// </summary>
public sealed class SettingsService
{
    /// <summary>Um campo com nome errado precisa ser recusado, e não ignorado em silêncio.</summary>
    private static readonly JsonSerializerOptions StrictJson = new(PlatformJson.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true
    };

    private readonly LiveOptions _live;
    private readonly SettingsStore _store;
    private readonly PlatformEngine _engine;
    private readonly EventLog _events;
    private readonly ReaderSupervisor _readers;
    private readonly EdgeGateway _edges;
    private readonly DeliverySignal _delivery;
    private readonly SqliteDatabase _database;
    private readonly IHostEnvironment _environment;
    private readonly TimeProvider _time;
    private readonly ILogger<SettingsService> _logger;
    private readonly Lock _gate = new();

    public SettingsService(
        LiveOptions live,
        SettingsStore store,
        PlatformEngine engine,
        EventLog events,
        ReaderSupervisor readers,
        EdgeGateway edges,
        DeliverySignal delivery,
        SqliteDatabase database,
        IHostEnvironment environment,
        TimeProvider time,
        ILogger<SettingsService> logger)
    {
        _live = live;
        _store = store;
        _engine = engine;
        _events = events;
        _readers = readers;
        _edges = edges;
        _delivery = delivery;
        _database = database;
        _environment = environment;
        _time = time;
        _logger = logger;
    }

    public SettingsView Get()
    {
        PlatformOptions options = _live.Current;
        IReadOnlyDictionary<string, StoredSection> stored = _store.Load();

        return new SettingsView
        {
            Origins = SettingsSections.All.ToDictionary(
                section => section,
                section => new SectionOrigin(stored.ContainsKey(section), stored.GetValueOrDefault(section)?.UpdatedAt)),
            General = new GeneralSettings { Site = options.Site, RetentionDays = options.Storage.RetentionDays },
            Readers = options.Readers,
            Zones = new ZoneSettings { Zones = options.Zones, Flows = options.Flows },
            Presence = options.Presence,
            Filter = options.Filter,
            Insights = options.Insights,
            Delivery = ToView(options.Delivery),
            Choices = new SettingsChoices(Enum.GetNames<SearchMode>(), EventTypes.All),
            Defaults = new SettingsDefaults(new PresenceOptions(), new InsightOptions(), new ReaderOptions()),
            System = DescribeSystem(options)
        };
    }

    /// <summary>Grava e aplica uma seção. Devolve os erros; com algum, nada muda.</summary>
    public IReadOnlyList<OptionsError> Save<T>(string section, JsonElement body) where T : class
    {
        T? input;

        try
        {
            input = body.Deserialize<T>(StrictJson);
        }
        catch (JsonException exception)
        {
            return [new OptionsError(exception.Path?.TrimStart('$', '.') is { Length: > 0 } path ? path : section,
                "O valor não tem o formato esperado, ou o campo não existe.")];
        }

        if (input is null || HasNullItem(input))
        {
            return [new OptionsError(section, "Envie a seção inteira.")];
        }

        lock (_gate)
        {
            object document = input;

            if (input is DeliveryInput delivery)
            {
                (StoredDelivery resolved, List<OptionsError> errors) = Resolve(delivery);

                if (errors.Count > 0)
                {
                    return errors;
                }

                document = resolved;
            }

            return Apply(ToSection(section, document), remove: null);
        }
    }

    /// <summary>Cadastra ou altera um leitor só, sem mexer nos outros.</summary>
    /// <param name="merge">Verdadeiro muda apenas os campos enviados (JSON Merge Patch, RFC 7396).</param>
    public IReadOnlyList<OptionsError> SaveReader(string readerId, JsonElement body, bool merge)
    {
        lock (_gate)
        {
            Dictionary<string, ReaderOptions> readers = new(_live.Current.Readers, StringComparer.OrdinalIgnoreCase);
            JsonNode? document = JsonSerializer.SerializeToNode(body);

            if (merge)
            {
                document = MergePatch(JsonSerializer.SerializeToNode(readers[readerId], PlatformJson.Options), document);
            }

            try
            {
                readers[readerId] = document.Deserialize<ReaderOptions>(StrictJson) ?? throw new JsonException();
            }
            catch (JsonException exception)
            {
                string field = exception.Path?.TrimStart('$', '.') is { Length: > 0 } path ? $"Readers:{readerId}:{path}" : $"Readers:{readerId}";
                return [new OptionsError(field, "O valor não tem o formato esperado, ou o campo não existe.")];
            }

            return Apply(ToSection(SettingsSections.Readers, readers), remove: null);
        }
    }

    public IReadOnlyList<OptionsError> DeleteReader(string readerId)
    {
        lock (_gate)
        {
            Dictionary<string, ReaderOptions> readers = new(_live.Current.Readers, StringComparer.OrdinalIgnoreCase);
            readers.Remove(readerId);
            return Apply(ToSection(SettingsSections.Readers, readers), remove: null);
        }
    }

    /// <summary>Descarta o que o painel salvou e volta ao que está no arquivo.</summary>
    public IReadOnlyList<OptionsError> Reset(string section)
    {
        lock (_gate)
        {
            return Apply(save: null, remove: section);
        }
    }

    /// <summary>Configuração de entrega ainda não salva, com os segredos mantidos já preenchidos, para teste.</summary>
    public (DeliveryOptions? Options, IReadOnlyList<OptionsError> Errors) Preview(DeliveryInput input)
    {
        lock (_gate)
        {
            (StoredDelivery stored, List<OptionsError> errors) = Resolve(input);

            if (errors.Count > 0)
            {
                return (null, errors);
            }

            PlatformOptions options = SettingsComposer.Compose(_live.Current, []);
            options.Delivery = SettingsComposer.ToOptions(stored, _live.File.Delivery);
            List<OptionsError> found = OptionsCheck.Check(options).Where(error => error.Field.StartsWith("Delivery", StringComparison.Ordinal)).ToList();

            if (string.IsNullOrWhiteSpace(options.Delivery.Url))
            {
                found.Add(new OptionsError("Delivery:Url", "Informe o endereço para testar."));
            }

            return (options.Delivery, found);
        }
    }

    private StoredSection ToSection(string section, object document)
    {
        return new StoredSection(section, JsonSerializer.Serialize(document, PlatformJson.Options), _time.GetUtcNow());
    }

    private static JsonNode? MergePatch(JsonNode? target, JsonNode? patch)
    {
        if (patch is not JsonObject changes)
        {
            return patch?.DeepClone();
        }

        JsonObject result = target as JsonObject ?? [];

        foreach ((string name, JsonNode? value) in changes)
        {
            if (value is null)
            {
                result.Remove(name);
            }
            else
            {
                result[name] = MergePatch(result[name], value);
            }
        }

        return result;
    }

    /// <summary>O desserializador aceita nulo dentro de listas mesmo quando o tipo não aceita.</summary>
    private static bool HasNullItem(object input)
    {
        return input switch
        {
            Dictionary<string, ReaderOptions> readers => readers.Values.Any(reader => reader is null),
            ZoneSettings zones => zones.Flows.Any(flow => flow is null)
                || zones.Zones.Values.Any(zone => zone is null || zone.Sources.Any(source => source is null)),
            DeliveryInput delivery => delivery.Headers.Any(header => header is null)
                || delivery.EventTypes.Any(type => type is null),
            _ => false
        };
    }

    private IReadOnlyList<OptionsError> Apply(StoredSection? save, string? remove)
    {
        string changed = save?.Section ?? remove!;
        List<StoredSection> sections = _store.Load().Values.Where(stored => stored.Section != changed).ToList();

        if (save is not null)
        {
            sections.Add(save);
        }

        PlatformOptions options;

        try
        {
            options = SettingsComposer.Compose(_live.File, sections);
        }
        catch (ArgumentException)
        {
            return [new OptionsError(changed, "Há dois itens com o mesmo nome; maiúsculas não diferenciam.")];
        }

        IReadOnlyList<OptionsError> errors = OptionsCheck.Check(options);

        if (errors.Count > 0)
        {
            return errors;
        }

        if (save is not null)
        {
            _store.Save(save);
        }
        else
        {
            _store.Delete(changed);
        }

        _live.Replace(options);
        _events.Publish(_engine.Reconfigure(options, _time.GetUtcNow()));
        _readers.Apply(options.Readers);
        _edges.Reconcile(options.Readers);
        _delivery.Restart();
        _logger.LogInformation("Configuração '{Section}' {Action} pelo painel.", changed, save is null ? "voltou ao arquivo" : "alterada");
        return [];
    }

    /// <summary>
    /// Troca "mantenha o atual" pelo que está guardado. Se o endereço mudou de servidor, exige o
    /// valor de novo: senão, quem altera o endereço receberia a credencial que não pode ler.
    /// </summary>
    private (StoredDelivery Stored, List<OptionsError> Errors) Resolve(DeliveryInput input)
    {
        DeliveryOptions current = _live.Current.Delivery;
        StoredDelivery? saved = _store.Load().TryGetValue(SettingsSections.Delivery, out StoredSection? section)
            ? PlatformJson.Deserialize<StoredDelivery>(section.Payload)
            : null;
        bool sameOrigin = SettingsComposer.IsSameOrigin(input.Url, current.Url);
        Dictionary<string, string?> headers = new(StringComparer.OrdinalIgnoreCase);
        List<OptionsError> errors = [];

        foreach (HeaderInput header in input.Headers)
        {
            string field = $"Delivery:Headers:{header.Name}";

            if (!headers.TryAdd(header.Name, header.Value))
            {
                errors.Add(new OptionsError(field, "Há dois cabeçalhos com este nome."));
            }
            else if (header.Value is null && SettingsComposer.FindHeader(current, header.Name) is null)
            {
                errors.Add(new OptionsError(field, "Informe o valor deste cabeçalho."));
            }
            else if (header.Value is null && !sameOrigin)
            {
                errors.Add(new OptionsError(field, "O endereço mudou de servidor. Informe o valor de novo, ou remova o cabeçalho."));
            }
            else if (header.Value is null)
            {
                headers[header.Name] = saved?.Headers
                    .FirstOrDefault(item => item.Key.Equals(header.Name, StringComparison.OrdinalIgnoreCase)).Value;
            }
        }

        StoredDelivery stored = new()
        {
            Enabled = input.Enabled,
            Url = string.IsNullOrWhiteSpace(input.Url) ? null : input.Url.Trim(),
            Format = input.Format,
            EventTypes = input.EventTypes,
            BatchSize = input.BatchSize,
            TimeoutSeconds = input.TimeoutSeconds,
            MaxBackoffSeconds = input.MaxBackoffSeconds,
            MaxPending = input.MaxPending,
            Headers = headers,
            SigningSecret = input.SigningSecret ?? saved?.SigningSecret
        };
        return (stored, errors);
    }

    private static DeliveryView ToView(DeliveryOptions delivery)
    {
        return new DeliveryView
        {
            Enabled = delivery.Enabled,
            Url = delivery.Url,
            Format = delivery.Format,
            EventTypes = delivery.EventTypes,
            BatchSize = delivery.BatchSize,
            TimeoutSeconds = delivery.TimeoutSeconds,
            MaxBackoffSeconds = delivery.MaxBackoffSeconds,
            MaxPending = delivery.MaxPending,
            HeaderNames = delivery.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList(),
            HasSigningSecret = !string.IsNullOrEmpty(delivery.SigningSecret)
        };
    }

    private SystemInfo DescribeSystem(PlatformOptions options)
    {
        return new SystemInfo
        {
            Version = typeof(SettingsService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion.Split('+')[0] ?? "–",
            Runtime = $"{RuntimeInformation.FrameworkDescription} em {RuntimeInformation.RuntimeIdentifier}",
            Environment = _environment.EnvironmentName,
            DatabasePath = _database.FilePath,
            DatabaseBytes = _database.SizeInBytes,
            HasApiKey = !string.IsNullOrWhiteSpace(options.Api.Key),
            StartedAt = _engine.GetTotals().StartedAt
        };
    }
}

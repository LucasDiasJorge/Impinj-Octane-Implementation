using System.Globalization;

namespace Rfid.Platform.Core.Presence;

/// <summary>
/// Traduz leitor + antena em zona de negócio. Sem mapeamento, a zona é o próprio leitor.
/// </summary>
public sealed class ZoneMap
{
    private const int AnyAntenna = 0;

    private readonly Dictionary<(string Reader, int Antenna), string> _zones = [];
    private readonly Dictionary<string, ZoneKind> _kinds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string From, string To), string> _flows = [];

    public ZoneMap(IReadOnlyDictionary<string, ZoneOptions>? zones = null, IEnumerable<FlowOptions>? flows = null)
    {
        foreach ((string name, ZoneOptions zone) in zones ?? new Dictionary<string, ZoneOptions>())
        {
            _kinds[name] = zone.Kind;

            foreach (string source in zone.Sources)
            {
                AddSource(name, source);
            }
        }

        foreach (FlowOptions flow in flows ?? [])
        {
            _flows[(Key(flow.From), Key(flow.To))] = flow.Name;
        }
    }

    public string Resolve(string readerId, int antenna)
    {
        string reader = Key(readerId);

        if (_zones.TryGetValue((reader, antenna), out string? exact))
        {
            return exact;
        }

        return _zones.TryGetValue((reader, AnyAntenna), out string? wildcard) ? wildcard : readerId;
    }

    public ZoneKind KindOf(string zone)
    {
        return _kinds.GetValueOrDefault(zone, ZoneKind.Transit);
    }

    public string? FindFlow(string? from, string to)
    {
        return from is null ? null : _flows.GetValueOrDefault((Key(from), Key(to)));
    }

    private void AddSource(string zone, string source)
    {
        int separator = source.LastIndexOf(':');
        string antennaText = separator < 0 ? string.Empty : source[(separator + 1)..].Trim();
        int antenna = AnyAntenna;

        bool valid = separator > 0
            && (antennaText == "*"
                || (int.TryParse(antennaText, NumberStyles.None, CultureInfo.InvariantCulture, out antenna) && antenna > 0));

        if (!valid)
        {
            throw new ArgumentException($"Zona '{zone}': origem '{source}' inválida. Use 'leitor:antena' ou 'leitor:*'.");
        }

        (string, int) key = (Key(source[..separator].Trim()), antenna);

        if (!_zones.TryAdd(key, zone))
        {
            throw new ArgumentException($"Zona '{zone}': a origem '{source}' já pertence à zona '{_zones[key]}'.");
        }
    }

    private static string Key(string value)
    {
        return value.ToUpperInvariant();
    }
}

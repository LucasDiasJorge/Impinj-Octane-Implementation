using System.Collections.Concurrent;
using Impinj.OctaneSdk;

namespace Impinj.Helpers;

/// <summary>
/// Acumulador de tags únicas com estatísticas de leitura.
/// </summary>
public sealed class TagAccumulator
{
    private readonly ConcurrentDictionary<string, TagStats> _tags;
    private readonly string? _prefixFilter;

    public int UniqueCount => _tags.Count;
    public IEnumerable<TagStats> Tags => _tags.Values;

    public TagAccumulator(string? prefixFilter = null)
    {
        _tags = new ConcurrentDictionary<string, TagStats>();
        _prefixFilter = prefixFilter;
    }

    public bool Add(Tag tag)
    {
        string epc = tag.Epc.ToString();

        if (!MatchesPrefixFilter(epc))
        {
            return false;
        }

        _tags.AddOrUpdate(
            epc,
            _ => CreateNewTagStats(tag, epc),
            (_, existing) => UpdateExistingTagStats(existing));

        return true;
    }

    public void Clear()
    {
        _tags.Clear();
    }

    private bool MatchesPrefixFilter(string epc)
    {
        if (_prefixFilter == null)
        {
            return true;
        }

        return epc.StartsWith(_prefixFilter, StringComparison.OrdinalIgnoreCase);
    }

    private static TagStats CreateNewTagStats(Tag tag, string epc)
    {
        return new TagStats
        {
            Epc = epc,
            FirstSeen = DateTime.UtcNow,
            LastSeen = DateTime.UtcNow,
            SeenCount = 1,
            Antenna = tag.AntennaPortNumber
        };
    }

    private static TagStats UpdateExistingTagStats(TagStats existing)
    {
        existing.LastSeen = DateTime.UtcNow;
        existing.SeenCount++;
        return existing;
    }
}

public sealed class TagStats
{
    public required string Epc { get; init; }
    public DateTime FirstSeen { get; init; }
    public DateTime LastSeen { get; set; }
    public int SeenCount { get; set; }
    public ushort Antenna { get; init; }
}


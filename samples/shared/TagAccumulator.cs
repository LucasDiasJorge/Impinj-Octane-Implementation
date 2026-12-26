using System.Collections.Concurrent;
using Impinj.OctaneSdk;

namespace Impinj.Samples;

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
        _prefixFilter = prefixFilter is null ? null : EpcText.Normalize(prefixFilter);
    }

    /// <returns>Verdadeiro na primeira vez que esta tag aparece.</returns>
    public bool Add(Tag tag)
    {
        string epc = tag.Epc.ToHexString();

        if (epc.Length == 0 || !MatchesPrefixFilter(epc))
        {
            return false;
        }

        // Quem chama é sempre a linha de execução do SDK, uma leitura por vez.
        if (_tags.TryGetValue(epc, out TagStats? existing))
        {
            existing.LastSeen = DateTime.UtcNow;
            existing.SeenCount += CountReads(tag);
            return false;
        }

        return _tags.TryAdd(epc, CreateNewTagStats(tag, epc));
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
            SeenCount = CountReads(tag),
            Antenna = tag.AntennaPortNumber
        };
    }

    private static int CountReads(Tag tag)
    {
        return tag.IsSeenCountPresent ? tag.TagSeenCount : 1;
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


using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Core.Stats;

/// <summary>
/// Memória das tags confirmadas nas últimas horas. É o que permite notar padrões que
/// uma leitura isolada não mostra: chips diferentes com o mesmo EPC, tags que piscam,
/// itens de outra empresa.
/// </summary>
internal sealed class TagLedger
{
    private const int MaxTidsPerTag = 4;

    private readonly int _capacity;
    private readonly TimeSpan _memory;
    private readonly Dictionary<string, LedgerEntry> _entries = new(StringComparer.Ordinal);

    public TagLedger(int capacity, TimeSpan memory)
    {
        _capacity = capacity;
        _memory = memory;
    }

    public IReadOnlyCollection<LedgerEntry> Entries => _entries.Values;

    public void RecordEntry(string epc, TagIdentity identity, string zone, bool flapped, DateTimeOffset at)
    {
        if (!_entries.TryGetValue(epc, out LedgerEntry? entry))
        {
            if (_entries.Count >= _capacity)
            {
                _entries.Remove(_entries.Values.MinBy(candidate => candidate.LastSeen)!.Identity.Epc);
            }

            entry = new LedgerEntry { Identity = identity };
            _entries[epc] = entry;
        }

        entry.Zone = zone;
        entry.Touch(at);

        if (flapped)
        {
            entry.Flaps.Enqueue(at);
        }
    }

    /// <summary>Só enriquece tags já confirmadas.</summary>
    public void RecordRead(TagRead read)
    {
        if (!_entries.TryGetValue(read.Epc, out LedgerEntry? entry))
        {
            return;
        }

        entry.LastRead = read;
        entry.Touch(read.ReceivedAt);

        if (TidDecoder.IsSerialized(read.Tid) && entry.Tids.Count < MaxTidsPerTag)
        {
            entry.Tids.Add(read.Tid!);
        }
    }

    public void Prune(DateTimeOffset now, TimeSpan flapMemory)
    {
        foreach (LedgerEntry entry in _entries.Values.ToList())
        {
            if (now - entry.LastSeen > _memory)
            {
                _entries.Remove(entry.Identity.Epc);
            }

            while (entry.Flaps.TryPeek(out DateTimeOffset oldest) && now - oldest > flapMemory)
            {
                entry.Flaps.Dequeue();
            }
        }
    }

    public void Purge(Func<TagRead, bool> isIgnored)
    {
        foreach (LedgerEntry entry in _entries.Values.Where(entry => entry.LastRead is not null).ToList())
        {
            if (isIgnored(entry.LastRead!))
            {
                _entries.Remove(entry.Identity.Epc);
            }
        }
    }
}

internal sealed class LedgerEntry
{
    public required TagIdentity Identity { get; init; }
    public string Zone { get; set; } = string.Empty;
    public DateTimeOffset LastSeen { get; private set; }
    public TagRead? LastRead { get; set; }
    public HashSet<string> Tids { get; } = new(StringComparer.Ordinal);
    public Queue<DateTimeOffset> Flaps { get; } = new();

    /// <summary>Uma leitura atrasada não faz a tag parecer mais antiga do que é.</summary>
    public void Touch(DateTimeOffset at)
    {
        LastSeen = at > LastSeen ? at : LastSeen;
    }
}

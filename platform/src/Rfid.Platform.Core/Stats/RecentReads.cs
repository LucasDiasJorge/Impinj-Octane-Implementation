using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Core.Stats;

/// <summary>
/// Últimas leituras brutas (ignoradas inclusive), usadas para simular regras.
/// </summary>
internal sealed class RecentReads
{
    private readonly TagRead[] _items;
    private int _next;
    private int _count;

    public RecentReads(int capacity)
    {
        _items = new TagRead[capacity];
    }

    public void Add(TagRead read)
    {
        _items[_next] = read;
        _next = (_next + 1) % _items.Length;
        _count = Math.Min(_count + 1, _items.Length);
    }

    public IEnumerable<TagRead> Items => _items.Take(_count);
}

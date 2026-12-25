using Rfid.Platform.Core.Model;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <summary>
/// Resume as leituras em trechos contínuos de tempo. Uma tag parada responde dezenas de vezes por
/// segundo; por janela, sai um registro só, com a contagem, a média do sinal e a última hora.
/// </summary>
internal sealed class ReadTimeline
{
    private readonly SessionClock _clock;
    private readonly Action<EdgeBatch> _emit;
    private readonly Lock _gate = new();
    private readonly Dictionary<GroupKey, Group> _groups = [];

    /// <summary>Início do trecho em andamento; nulo enquanto não se sabe nada do leitor.</summary>
    private DateTimeOffset? _from;

    private bool _online;
    private string? _error;
    private long _rawReads;
    private long _records;

    public ReadTimeline(SessionClock clock, Action<EdgeBatch> emit)
    {
        _clock = clock;
        _emit = emit;
    }

    public TimeSpan IgnoredWindow { get; set; } = TimeSpan.FromSeconds(30);
    public long RawReads => Interlocked.Read(ref _rawReads);
    public long Records => Interlocked.Read(ref _records);

    /// <summary>O leitor conectou ou caiu: encerra o trecho anterior e começa outro.</summary>
    public void SetState(bool online, string? error = null)
    {
        lock (_gate)
        {
            if (_from is not null && _online == online && _error == error)
            {
                return;
            }

            DateTimeOffset now = _clock.GetUtcNow();
            Close(now, evenIfEmpty: true, everything: false);
            _from = now;
            _online = online;
            _error = error;
        }
    }

    public void Add(TagRead read, bool ignored)
    {
        if (read.Epc.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            GroupKey key = new(read.Epc, read.Tid, read.Antenna, ignored);

            if (!_groups.TryGetValue(key, out Group? group))
            {
                group = new Group { FirstAt = read.ReceivedAt, LastAt = read.ReceivedAt };
                _groups[key] = group;
            }

            group.Count += read.Count;
            group.LastAt = read.ReceivedAt > group.LastAt ? read.ReceivedAt : group.LastAt;

            if (read.RssiDbm is { } rssi)
            {
                group.RssiSum += rssi;
                group.RssiCount++;
            }

            _rawReads += read.Count;
        }
    }

    /// <summary>Fecha o trecho se ele tiver leituras ou se já passou tempo demais sem avisar.</summary>
    /// <param name="everything">Inclui o que o filtro ignorou e ainda esperava a janela dele.</param>
    public void Cut(bool everything = false)
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            Close(now, evenIfEmpty: everything || now - _from >= EdgeProtocol.IdleInterval, everything);
        }
    }

    private void Close(DateTimeOffset now, bool evenIfEmpty, bool everything)
    {
        if (_from is not { } from)
        {
            return;
        }

        List<EdgeRead> reads = [];

        foreach ((GroupKey key, Group group) in _groups
            .Where(entry => everything || !entry.Key.Ignored || now - entry.Value.FirstAt >= IgnoredWindow)
            .ToList())
        {
            _groups.Remove(key);
            reads.Add(new EdgeRead
            {
                Epc = key.Epc,
                Tid = key.Tid,
                Antenna = key.Antenna,
                Rssi = group.RssiCount == 0 ? null : Math.Round(group.RssiSum / group.RssiCount, 1),
                At = (long)(group.LastAt - from).TotalMilliseconds,
                Count = group.Count
            });
        }

        if (reads.Count == 0 && !evenIfEmpty)
        {
            return;
        }

        reads.Sort((left, right) => left.At.CompareTo(right.At));
        _records += reads.Count;

        // Um trecho nunca passa do que cabe em um envio. Todos os pedaços cobrem o mesmo tempo.
        foreach (EdgeRead[] chunk in reads.Count == 0 ? [[]] : reads.Chunk(EdgeProtocol.MaxReads))
        {
            _emit(new EdgeBatch
            {
                Id = Guid.CreateVersion7().ToString("N"),
                Session = _clock.Session,
                From = from,
                Until = now,
                Online = _online,
                Error = _error,
                Reads = chunk
            });
        }

        _from = now;
    }

    private readonly record struct GroupKey(string Epc, string? Tid, int Antenna, bool Ignored);

    private sealed class Group
    {
        public DateTimeOffset FirstAt { get; init; }
        public DateTimeOffset LastAt { get; set; }
        public int Count { get; set; }
        public double RssiSum { get; set; }
        public int RssiCount { get; set; }
    }
}

using System.Collections.Concurrent;

namespace Impinj.Samples;

/// <summary>
/// Filtro temporal para evitar reportes duplicados de tags.
/// Útil para integração com APIs externas.
/// </summary>
public sealed class TagDebouncer
{
    private readonly ConcurrentDictionary<string, DateTime> _lastSeenTimes;
    private readonly TimeSpan _debounceInterval;

    public int SeenCount => _lastSeenTimes.Count;

    public TagDebouncer(TimeSpan debounceInterval)
    {
        _lastSeenTimes = new ConcurrentDictionary<string, DateTime>();
        _debounceInterval = debounceInterval;
    }

    public TagDebouncer(int seconds) : this(TimeSpan.FromSeconds(seconds))
    {
    }

    /// <summary>
    /// Verifica se a tag deve ser reportada (não foi vista recentemente).
    /// </summary>
    public bool ShouldReport(string epc)
    {
        DateTime now = DateTime.UtcNow;

        if (_lastSeenTimes.TryGetValue(epc, out DateTime lastSeenTime))
        {
            TimeSpan elapsed = now - lastSeenTime;

            if (elapsed < _debounceInterval)
            {
                return false;
            }
        }

        _lastSeenTimes[epc] = now;
        return true;
    }

    public void Clear()
    {
        _lastSeenTimes.Clear();
    }
}


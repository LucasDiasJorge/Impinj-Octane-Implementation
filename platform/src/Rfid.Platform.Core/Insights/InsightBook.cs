namespace Rfid.Platform.Core.Insights;

public sealed record InsightChanges(IReadOnlyList<Insight> Raised, IReadOnlyList<Insight> Changed);

/// <summary>
/// Ciclo de vida dos insights: avisa uma vez, atualiza em silêncio, resolve sozinho.
/// </summary>
public sealed class InsightBook
{
    private const int MaxClosedInsights = 500;

    private InsightOptions _options;
    private readonly Dictionary<string, Insight> _byKey = new(StringComparer.Ordinal);

    public InsightBook(InsightOptions options)
    {
        _options = options;
    }

    public IReadOnlyCollection<Insight> All => _byKey.Values;

    public void Reconfigure(InsightOptions options)
    {
        _options = options;
    }

    public void Restore(IEnumerable<Insight> insights, DateTimeOffset now)
    {
        foreach (Insight insight in insights)
        {
            // Depois de reiniciar, os detectores precisam de um tempo para reencontrar o problema.
            _byKey[insight.Finding.Key] = insight.Status == InsightStatus.Active
                ? insight with { UpdatedAt = now }
                : insight;
        }
    }

    public Insight? Find(string id)
    {
        return _byKey.Values.FirstOrDefault(insight => insight.Id == id);
    }

    public InsightChanges Reconcile(IReadOnlyCollection<Finding> findings, DateTimeOffset now)
    {
        List<Insight> raised = [];
        List<Insight> changed = [];

        foreach (Finding finding in findings)
        {
            if (!_byKey.TryGetValue(finding.Key, out Insight? known))
            {
                raised.Add(Store(new Insight
                {
                    Id = Guid.CreateVersion7().ToString("N"),
                    Finding = finding,
                    RaisedAt = now,
                    UpdatedAt = now
                }));
            }
            else if (known.Status == InsightStatus.Active || IsMuted(known, now))
            {
                Store(known with { Finding = finding, UpdatedAt = now });
            }
            else
            {
                raised.Add(Store(known with
                {
                    Finding = finding,
                    Status = InsightStatus.Active,
                    RaisedAt = now,
                    UpdatedAt = now,
                    DismissedUntil = null,
                    Recurrences = known.Recurrences + 1
                }));
            }
        }

        foreach (Insight insight in _byKey.Values.ToList())
        {
            if (insight.Status == InsightStatus.Active
                && (now - insight.UpdatedAt).TotalSeconds > _options.ResolveAfterSeconds)
            {
                changed.Add(Store(insight with { Status = InsightStatus.Resolved, UpdatedAt = now }));
            }
        }

        PruneClosed();
        return new InsightChanges(raised, changed);
    }

    public Insight? Dismiss(string id, DateTimeOffset now)
    {
        return Find(id) is { } insight
            ? Store(insight with
            {
                Status = InsightStatus.Dismissed,
                UpdatedAt = now,
                DismissedUntil = now.AddHours(_options.DismissHours)
            })
            : null;
    }

    public Insight? MarkApplied(string id, DateTimeOffset now)
    {
        return Find(id) is { } insight
            ? Store(insight with { Status = InsightStatus.Applied, UpdatedAt = now })
            : null;
    }

    private static bool IsMuted(Insight insight, DateTimeOffset now)
    {
        return insight.Status == InsightStatus.Dismissed && insight.DismissedUntil > now;
    }

    private Insight Store(Insight insight)
    {
        _byKey[insight.Finding.Key] = insight;
        return insight;
    }

    private void PruneClosed()
    {
        List<Insight> closed = _byKey.Values.Where(insight => insight.Status != InsightStatus.Active).ToList();

        foreach (Insight insight in closed.OrderByDescending(insight => insight.UpdatedAt).Skip(MaxClosedInsights))
        {
            _byKey.Remove(insight.Finding.Key);
        }
    }
}

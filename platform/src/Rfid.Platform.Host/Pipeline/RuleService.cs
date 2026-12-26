using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Pipeline;

/// <summary>Altera regras no banco e no motor como uma operação só.</summary>
public sealed class RuleService
{
    private readonly PlatformStore _store;
    private readonly PlatformEngine _engine;
    private readonly EventLog _events;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();

    public RuleService(PlatformStore store, PlatformEngine engine, EventLog events, TimeProvider time)
    {
        _store = store;
        _engine = engine;
        _events = events;
        _time = time;
    }

    public IReadOnlyList<IgnoreRule> List()
    {
        return _store.GetRules();
    }

    public IgnoreRule Create(IgnoreRule rule)
    {
        IgnoreRule created = rule with
        {
            Id = Guid.CreateVersion7().ToString("N"),
            CreatedAt = _time.GetUtcNow()
        };

        lock (_gate)
        {
            _store.SaveRule(created);
            Reload();
        }

        return created;
    }

    public IgnoreRule? Update(string id, IgnoreRule rule)
    {
        lock (_gate)
        {
            IgnoreRule? current = _store.GetRules().FirstOrDefault(candidate => candidate.Id == id);

            if (current is null)
            {
                return null;
            }

            IgnoreRule updated = rule with { Id = id, CreatedAt = current.CreatedAt, Origin = current.Origin };
            _store.SaveRule(updated);
            Reload();
            return updated;
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            bool deleted = _store.DeleteRule(id);

            if (deleted)
            {
                Reload();
            }

            return deleted;
        }
    }

    /// <summary>Aceita a sugestão de um insight, criando a regra que ele propôs.</summary>
    public IgnoreRule? ApplySuggestion(Insight insight)
    {
        if (insight.Finding.SuggestedRule is not { } suggestion)
        {
            return null;
        }

        IgnoreRule created = Create(suggestion with
        {
            Origin = $"insight:{insight.Id}",
            Note = insight.Finding.Message
        });

        if (_engine.MarkInsightApplied(insight.Id, _time.GetUtcNow()) is { } applied)
        {
            _store.SaveInsight(applied);
        }

        return created;
    }

    private void Reload()
    {
        _events.Publish(_engine.LoadRules(_store.GetRules(), _time.GetUtcNow()));
    }
}

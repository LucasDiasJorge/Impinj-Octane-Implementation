using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Core.Filtering;

public sealed class FilterOptions
{
    /// <summary>
    /// O que fazer com tags que não casam com nenhuma regra.
    /// <see cref="RuleAction.Ignore"/> transforma o filtro em lista de permissão.
    /// </summary>
    public RuleAction DefaultAction { get; set; } = RuleAction.Allow;
}

public readonly record struct FilterDecision(bool Ignored, string? RuleId);

public sealed record RuleHits(long Reads, DateTimeOffset? LastHitAt, string? LastEpc);

/// <summary>
/// Filtro de ignore. Ordem de decisão: exceções (Allow) → regras de Ignore → ação padrão.
/// </summary>
public sealed class IgnoreFilter
{
    private readonly Action<string, TagRead>? _onHit;
    private readonly Dictionary<string, MutableHits> _hits = new(StringComparer.Ordinal);
    private CompiledRule[] _rules = [];

    public IgnoreFilter(FilterOptions options, Action<string, TagRead>? onHit = null)
    {
        DefaultAction = options.DefaultAction;
        _onHit = onHit;
    }

    /// <summary>O que acontece com tags que não casam com nenhuma regra.</summary>
    public RuleAction DefaultAction { get; set; }

    public IReadOnlyList<IgnoreRule> Rules { get; private set; } = [];

    public void Load(IEnumerable<IgnoreRule> rules)
    {
        // Allow primeiro: a primeira regra que casa decide.
        _rules = rules
            .OrderByDescending(rule => rule.Action == RuleAction.Allow)
            .ThenBy(rule => rule.CreatedAt)
            .Select(rule => new CompiledRule(rule))
            .ToArray();
        Rules = _rules.Select(compiled => compiled.Rule).ToList();

        HashSet<string> currentIds = _rules.Select(compiled => compiled.Rule.Id).ToHashSet(StringComparer.Ordinal);

        foreach (string removedId in _hits.Keys.Where(id => !currentIds.Contains(id)).ToList())
        {
            _hits.Remove(removedId);
        }
    }

    /// <summary>Decide sobre uma leitura e contabiliza os acertos de cada regra.</summary>
    public FilterDecision Evaluate(TagRead read, TagIdentity identity)
    {
        return Decide(read, identity, countHits: true);
    }

    /// <summary>Mesma decisão, sem mexer nos contadores.</summary>
    public FilterDecision Peek(TagRead read, TagIdentity identity)
    {
        return Decide(read, identity, countHits: false);
    }

    public RuleHits GetHits(string ruleId)
    {
        return _hits.TryGetValue(ruleId, out MutableHits? hits)
            ? new RuleHits(hits.Reads, hits.LastHitAt, hits.LastEpc)
            : new RuleHits(0, null, null);
    }

    private FilterDecision Decide(TagRead read, TagIdentity identity, bool countHits)
    {
        FilterDecision? decision = null;

        foreach (CompiledRule compiled in _rules)
        {
            bool enforced = compiled.Rule.Mode == RuleMode.Enforce;

            // Depois da decisão só interessam as regras em modo Monitor, que apenas contam.
            if ((decision is not null && enforced)
                || !compiled.IsActive(read.ReceivedAt)
                || !compiled.Matches(read, identity))
            {
                continue;
            }

            if (countHits)
            {
                CountHit(compiled.Rule.Id, read);
            }

            if (enforced)
            {
                decision = new FilterDecision(compiled.Rule.Action == RuleAction.Ignore, compiled.Rule.Id);
            }
        }

        return decision ?? new FilterDecision(DefaultAction == RuleAction.Ignore, null);
    }

    private void CountHit(string ruleId, TagRead read)
    {
        if (!_hits.TryGetValue(ruleId, out MutableHits? hits))
        {
            hits = new MutableHits();
            _hits[ruleId] = hits;
        }

        hits.Reads += read.Count;
        hits.LastHitAt = read.ReceivedAt;
        hits.LastEpc = read.Epc;
        _onHit?.Invoke(ruleId, read);
    }

    private sealed class MutableHits
    {
        public long Reads { get; set; }
        public DateTimeOffset? LastHitAt { get; set; }
        public string? LastEpc { get; set; }
    }
}

using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Edge;

/// <summary>
/// O filtro de ignore da central, avaliado junto do leitor. O que ele pega não é jogado fora: vira
/// contagem, para as regras e os relatórios da central continuarem dizendo quanto foi ignorado.
/// </summary>
internal sealed class LocalFilter
{
    private const int IdentityCacheCapacity = 5_000;

    private readonly Lock _gate = new();
    private readonly IgnoreFilter _filter = new(new FilterOptions());
    private readonly Dictionary<string, TagIdentity> _identities = new(StringComparer.Ordinal);

    public void Load(RuleAction defaultAction, IReadOnlyList<IgnoreRule> rules)
    {
        lock (_gate)
        {
            _filter.Load(rules);
            _filter.DefaultAction = defaultAction;
        }
    }

    public bool IsIgnored(TagRead read)
    {
        lock (_gate)
        {
            if (!_identities.TryGetValue(read.Epc, out TagIdentity? identity))
            {
                if (_identities.Count >= IdentityCacheCapacity)
                {
                    _identities.Clear();
                }

                identity = EpcDecoder.Decode(read.Epc);
                _identities[read.Epc] = identity;
            }

            return _filter.Peek(read, identity).Ignored;
        }
    }
}

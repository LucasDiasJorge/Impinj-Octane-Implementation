using System.Text.RegularExpressions;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Core.Filtering;

/// <summary>
/// Regra pré-processada para avaliação rápida a cada leitura.
/// </summary>
internal sealed class CompiledRule
{
    private readonly HashSet<string>? _epcs;
    private readonly string? _epcPrefix;
    private readonly Regex? _epcRegex;
    private readonly string? _tidPrefix;
    private readonly HashSet<string>? _companyPrefixes;
    private readonly HashSet<string>? _schemes;
    private readonly HashSet<string>? _readerIds;
    private readonly HashSet<int>? _antennas;
    private readonly double? _rssiBelowDbm;

    public IgnoreRule Rule { get; }

    public CompiledRule(IgnoreRule rule)
    {
        RuleMatch match = rule.Match;

        Rule = rule;
        _epcs = ToSet(match.Epcs?.Select(HexText.Normalize), StringComparer.Ordinal);
        _epcPrefix = NullIfEmpty(HexText.Normalize(match.EpcPrefix));
        _tidPrefix = NullIfEmpty(HexText.Normalize(match.TidPrefix));
        _companyPrefixes = ToSet(match.CompanyPrefixes, StringComparer.Ordinal);
        _schemes = ToSet(match.Schemes, StringComparer.Ordinal);
        _readerIds = ToSet(match.ReaderIds, StringComparer.OrdinalIgnoreCase);
        _antennas = ToSet(match.Antennas, null);
        _rssiBelowDbm = match.RssiBelowDbm;

        if (!string.IsNullOrWhiteSpace(match.EpcRegex))
        {
            _epcRegex = new Regex(match.EpcRegex, RuleValidator.EpcRegexOptions);
        }
    }

    public bool IsActive(DateTimeOffset now)
    {
        return Rule.Enabled && (Rule.ExpiresAt is null || Rule.ExpiresAt > now);
    }

    public bool Matches(TagRead read, TagIdentity identity)
    {
        return (_readerIds is null || _readerIds.Contains(read.ReaderId))
            && (_antennas is null || _antennas.Contains(read.Antenna))
            && (_rssiBelowDbm is null || read.RssiDbm < _rssiBelowDbm)
            && (_epcs is null || _epcs.Contains(read.Epc))
            && (_epcPrefix is null || read.Epc.StartsWith(_epcPrefix, StringComparison.Ordinal))
            && (_tidPrefix is null || read.Tid?.StartsWith(_tidPrefix, StringComparison.Ordinal) == true)
            && (_schemes is null || _schemes.Contains(identity.Scheme))
            && (_companyPrefixes is null
                || (identity.CompanyPrefix is not null && _companyPrefixes.Contains(identity.CompanyPrefix)))
            && (_epcRegex is null || _epcRegex.IsMatch(read.Epc));
    }

    private static string? NullIfEmpty(string value)
    {
        return value.Length == 0 ? null : value;
    }

    private static HashSet<T>? ToSet<T>(IEnumerable<T>? values, IEqualityComparer<T>? comparer)
    {
        HashSet<T> set = new(values ?? [], comparer);
        return set.Count == 0 ? null : set;
    }
}

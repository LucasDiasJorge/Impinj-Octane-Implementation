using System.Text.RegularExpressions;
using Rfid.Platform.Core.Epc;

namespace Rfid.Platform.Core.Filtering;

public static class RuleValidator
{
    private const double LowestRssi = -100;

    /// <summary>
    /// NonBacktracking garante tempo linear: uma regex ruim cadastrada pela API
    /// não consegue travar o processamento de leituras.
    /// </summary>
    internal const RegexOptions EpcRegexOptions =
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static IReadOnlyList<string> Validate(IgnoreRule rule)
    {
        List<string> errors = [];
        RuleMatch match = rule.Match;

        if (string.IsNullOrWhiteSpace(rule.Name))
        {
            errors.Add("Informe um nome para a regra.");
        }

        if (match.IsEmpty)
        {
            errors.Add("Informe ao menos uma condição; uma regra vazia casaria com todas as tags.");
        }

        ValidateHex(errors, "epcPrefix", match.EpcPrefix);
        ValidateHex(errors, "tidPrefix", match.TidPrefix);

        foreach (string epc in match.Epcs ?? [])
        {
            ValidateHex(errors, "epcs", epc);
        }

        ValidateRegex(errors, match.EpcRegex);

        if (match.CompanyPrefixes?.Any(prefix => !prefix.All(char.IsAsciiDigit) || prefix.Length is < 6 or > 12) == true)
        {
            errors.Add("companyPrefixes: use de 6 a 12 dígitos decimais.");
        }

        if (match.Schemes?.Any(scheme => !EpcSchemes.All.Contains(scheme)) == true)
        {
            errors.Add($"schemes: use um destes valores: {string.Join(", ", EpcSchemes.All)}.");
        }

        if (match.Antennas?.Any(antenna => antenna < 1) == true)
        {
            errors.Add("antennas: a numeração começa em 1.");
        }

        if (match.RssiBelowDbm is < LowestRssi or > 0)
        {
            errors.Add("rssiBelowDbm: use um valor entre -100 e 0.");
        }

        return errors;
    }

    private static void ValidateHex(List<string> errors, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!HexText.IsHex(HexText.Normalize(value)))
        {
            errors.Add($"{field}: '{value}' não é hexadecimal.");
        }
    }

    private static void ValidateRegex(List<string> errors, string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return;
        }

        try
        {
            _ = new Regex(pattern, EpcRegexOptions);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            errors.Add($"epcRegex: expressão inválida ou não suportada ({exception.Message}).");
        }
    }
}

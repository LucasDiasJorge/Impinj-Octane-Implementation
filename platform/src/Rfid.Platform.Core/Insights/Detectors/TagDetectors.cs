using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;

namespace Rfid.Platform.Core.Insights.Detectors;

internal interface IInsightDetector
{
    IEnumerable<Finding> Detect(InsightContext context);
}

/// <summary>
/// Tags esquecidas no campo de uma zona de passagem: etiqueta colada na estrutura,
/// sucata, item encostado. Geram leitura infinita sem significar movimento.
/// </summary>
internal sealed class ParasiteTagDetector : IInsightDetector
{
    private const int MaxEpcsInRule = 200;

    public IEnumerable<Finding> Detect(InsightContext context)
    {
        TimeSpan threshold = TimeSpan.FromMinutes(context.Options.ParasiteAfterMinutes);

        IEnumerable<IGrouping<string, PresentTag>> parasitesByZone = context.Present
            .Where(tag => context.Zones.KindOf(tag.Zone) == ZoneKind.Transit)
            .Where(tag => context.IsOnline(tag.ReaderId) && context.Now - tag.ZoneSince > threshold)
            .GroupBy(tag => tag.Zone);

        foreach (IGrouping<string, PresentTag> group in parasitesByZone)
        {
            List<PresentTag> parasites = group.OrderBy(tag => tag.ZoneSince).Take(MaxEpcsInRule).ToList();
            TimeSpan longest = context.Now - parasites[0].ZoneSince;
            string subject = TextFormat.Count(parasites.Count, "tag parada", "tags paradas");

            yield return new Finding
            {
                Key = $"{InsightKinds.ParasiteTags}:{group.Key}",
                Kind = InsightKinds.ParasiteTags,
                Severity = InsightSeverity.Warning,
                Title = $"{subject} em {group.Key}",
                Message = $"{group.Key} é zona de passagem, mas tem {subject} respondendo sem parar "
                    + $"há até {TextFormat.Duration(longest)}.",
                Recommendation = "Retire as tags do campo da antena ou aceite a regra para ignorá-las. "
                    + "Se a zona é de armazenagem, marque-a como Armazenagem nas configurações.",
                Evidence = new Dictionary<string, object?>
                {
                    ["zone"] = group.Key,
                    ["epcs"] = parasites.Select(tag => tag.Epc).ToList(),
                    ["longestSeconds"] = Math.Round(longest.TotalSeconds)
                },
                SuggestedRule = new IgnoreRule
                {
                    Name = $"Tags paradas em {group.Key}",
                    Match = new RuleMatch { Epcs = parasites.Select(tag => tag.Epc).ToList() }
                }
            };
        }
    }
}

/// <summary>
/// Itens de outra empresa em meio à operação: roupa e calçado de quem passa, embalagem de fornecedor.
/// </summary>
internal sealed class ForeignTagDetector : IInsightDetector
{
    private const int MaxPrefixesInMessage = 3;

    public IEnumerable<Finding> Detect(InsightContext context)
    {
        List<(string Prefix, int Tags)> companies = context.Ledger
            .Where(entry => entry.Identity.CompanyPrefix is not null)
            .GroupBy(entry => entry.Identity.CompanyPrefix!)
            .Select(group => (group.Key, group.Count()))
            .OrderByDescending(company => company.Item2)
            .ToList();

        int total = companies.Sum(company => company.Tags);

        if (companies.Count < 2 || total < context.Options.MinTagsForCompanyProfile)
        {
            yield break;
        }

        (string dominant, int dominantTags) = companies[0];
        double share = (double)dominantTags / total;

        if (share < context.Options.DominantCompanyShare)
        {
            yield break;
        }

        List<string> foreign = companies.Skip(1).Select(company => company.Prefix).ToList();
        int foreignTags = total - dominantTags;
        string examples = string.Join(", ", foreign.Take(MaxPrefixesInMessage));

        yield return new Finding
        {
            Key = InsightKinds.ForeignTags,
            Kind = InsightKinds.ForeignTags,
            Severity = InsightSeverity.Info,
            Title = $"{TextFormat.Count(foreignTags, "tag", "tags")} de outras empresas",
            Message = $"{TextFormat.Percent(share)} das tags usam o prefixo GS1 {dominant}. "
                + $"As demais vêm de {TextFormat.Count(foreign.Count, "outro prefixo", "outros prefixos")} ({examples}).",
            Recommendation = "Costumam ser roupas, calçados ou embalagens de terceiros. Aceite a regra para "
                + "ignorar esses prefixos, ou descarte o insight se forem fornecedores legítimos.",
            Evidence = new Dictionary<string, object?>
            {
                ["dominantPrefix"] = dominant,
                ["dominantShare"] = Math.Round(share, 3),
                ["foreignPrefixes"] = foreign,
                ["foreignTags"] = foreignTags
            },
            SuggestedRule = new IgnoreRule
            {
                Name = "Tags de outras empresas",
                Match = new RuleMatch { CompanyPrefixes = foreign }
            }
        };
    }
}

/// <summary>Tags que nunca foram gravadas com um EPC próprio.</summary>
internal sealed class UnprogrammedTagDetector : IInsightDetector
{
    /// <summary>Acima disso, o EPC de fábrica é o padrão da operação, não uma exceção.</summary>
    private const double OperationalShare = 0.5;

    public IEnumerable<Finding> Detect(InsightContext context)
    {
        List<LedgerEntry> unprogrammed = context.Ledger
            .Where(entry => entry.Identity.Scheme is EpcSchemes.Unprogrammed or EpcSchemes.Blank)
            .ToList();

        if (unprogrammed.Count < context.Options.MinUnprogrammedTags)
        {
            yield break;
        }

        double share = (double)unprogrammed.Count / context.Ledger.Count;
        bool isOperational = share >= OperationalShare;
        string subject = TextFormat.Count(unprogrammed.Count, "tag", "tags");

        yield return new Finding
        {
            Key = InsightKinds.UnprogrammedTags,
            Kind = InsightKinds.UnprogrammedTags,
            Severity = InsightSeverity.Info,
            Title = $"{subject} com EPC de fábrica",
            Message = $"{TextFormat.Percent(share)} das tags recentes ainda têm o EPC de fábrica ou zerado, "
                + "que não identifica produto nem empresa.",
            Recommendation = isOperational
                ? "A operação parece depender desses EPCs. Grave códigos GS1 (veja write-tag-data) para ganhar "
                    + "GTIN e número de série nos eventos."
                : "Grave as tags que são suas (veja write-tag-data) e aceite a regra para ignorar as demais.",
            Evidence = new Dictionary<string, object?>
            {
                ["tags"] = unprogrammed.Count,
                ["share"] = Math.Round(share, 3),
                ["sampleEpcs"] = unprogrammed.Take(10).Select(entry => entry.Identity.Epc).ToList()
            },
            SuggestedRule = isOperational
                ? null
                : new IgnoreRule
                {
                    Name = "Tags não gravadas",
                    Match = new RuleMatch { Schemes = [EpcSchemes.Unprogrammed, EpcSchemes.Blank] }
                }
        };
    }
}

/// <summary>
/// O TID é único por chip. Um EPC respondendo com mais de um TID é clone ou erro de gravação.
/// </summary>
internal sealed class DuplicateEpcDetector : IInsightDetector
{
    private const int MaxFindings = 20;

    public IEnumerable<Finding> Detect(InsightContext context)
    {
        IEnumerable<LedgerEntry> duplicated = context.Ledger
            .Where(entry => entry.Tids.Count > 1 && entry.Identity.Scheme != EpcSchemes.Blank)
            .OrderByDescending(entry => entry.LastSeen)
            .Take(MaxFindings);

        foreach (LedgerEntry entry in duplicated)
        {
            string epc = entry.Identity.Epc;

            yield return new Finding
            {
                Key = $"{InsightKinds.DuplicateEpc}:{epc}",
                Kind = InsightKinds.DuplicateEpc,
                Severity = InsightSeverity.Critical,
                Title = $"EPC repetido em {TextFormat.Number(entry.Tids.Count)} chips",
                Message = $"O EPC {epc} foi lido em chips com TIDs diferentes. "
                    + "O TID vem gravado de fábrica, então são etiquetas físicas distintas.",
                Recommendation = "Verifique se houve erro na gravação do lote. Se não houve, trate como possível clonagem.",
                Evidence = new Dictionary<string, object?>
                {
                    ["epc"] = epc,
                    ["tids"] = entry.Tids.ToList(),
                    ["chips"] = entry.Tids.Select(TidDecoder.DescribeChip).Distinct().ToList(),
                    ["zone"] = entry.Zone
                }
            };
        }
    }
}

/// <summary>Tags que somem e voltam no mesmo lugar, sinal de cobertura de rádio no limite.</summary>
internal sealed class UnstableTagDetector : IInsightDetector
{
    public IEnumerable<Finding> Detect(InsightContext context)
    {
        IEnumerable<IGrouping<string, LedgerEntry>> unstableByZone = context.Ledger
            .Where(entry => entry.Flaps.Count >= context.Options.UnstableFlaps)
            .GroupBy(entry => entry.Zone);

        foreach (IGrouping<string, LedgerEntry> group in unstableByZone)
        {
            List<LedgerEntry> unstable = group.OrderByDescending(entry => entry.Flaps.Count).ToList();

            yield return new Finding
            {
                Key = $"{InsightKinds.UnstableTags}:{group.Key}",
                Kind = InsightKinds.UnstableTags,
                Severity = InsightSeverity.Warning,
                Title = $"Leitura instável em {group.Key}",
                Message = $"{TextFormat.Count(unstable.Count, "tag some e volta", "tags somem e voltam")} sem sair do lugar. "
                    + $"No pior caso, {TextFormat.Number(unstable[0].Flaps.Count)} vezes na última hora.",
                Recommendation = "A plataforma já aumentou a tolerância dessas tags. Para resolver na origem, "
                    + "reposicione a antena, aumente a potência ou afaste as tags de metal e líquido.",
                Evidence = new Dictionary<string, object?>
                {
                    ["zone"] = group.Key,
                    ["tags"] = unstable.Take(10)
                        .Select(entry => new { epc = entry.Identity.Epc, flaps = entry.Flaps.Count })
                        .ToList()
                }
            };
        }
    }
}

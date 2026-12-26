using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Stats;

namespace Rfid.Platform.Core.Insights.Detectors;

/// <summary>
/// Antena que capta muita tag de relance, vinda de fora da área de interesse. Quando o sinal
/// separa bem fantasmas de tags reais, sugere o corte de RSSI exato.
/// </summary>
internal sealed class GhostReadDetector : IInsightDetector
{
    private const double GhostCoverage = 0.9;
    private const double AcceptableLoss = 0.05;

    public IEnumerable<Finding> Detect(InsightContext context)
    {
        foreach (AntennaMonitor antenna in context.Antennas)
        {
            int total = antenna.Outcomes.Count;
            int ghosts = antenna.Outcomes.Count(outcome => outcome.Ghost);

            if (total < context.Options.MinTagsForGhostRatio
                || (double)ghosts / total < context.Options.GhostRatio)
            {
                continue;
            }

            string label = $"antena {antenna.Antenna} de {antenna.ReaderId}";
            double? cutoff = FindCutoff(antenna.Outcomes);

            yield return new Finding
            {
                Key = $"{InsightKinds.GhostReads}:{antenna.ReaderId}:{antenna.Antenna}",
                Kind = InsightKinds.GhostReads,
                Severity = InsightSeverity.Warning,
                Title = $"Leituras fantasma na {label}",
                Message = $"{TextFormat.Percent((double)ghosts / total)} das tags vistas por esta antena aparecem "
                    + "de relance e nunca se confirmam. Elas já não viram evento, mas ocupam tempo de leitura.",
                Recommendation = cutoff is null
                    ? "O sinal delas se mistura ao das tags reais, então um corte por RSSI perderia leitura boa. "
                        + "Reduza a potência ou mude o ângulo da antena."
                    : $"Um corte em {TextFormat.Number(cutoff.Value)} dBm elimina quase todas e preserva ao menos "
                        + $"{TextFormat.Percent(1 - AcceptableLoss)} das tags reais. Reduzir a potência tem efeito parecido.",
                Evidence = new Dictionary<string, object?>
                {
                    ["readerId"] = antenna.ReaderId,
                    ["antenna"] = antenna.Antenna,
                    ["ghosts"] = ghosts,
                    ["tagsEvaluated"] = total,
                    ["suggestedCutoffDbm"] = cutoff
                },
                SuggestedRule = cutoff is null
                    ? null
                    : new IgnoreRule
                    {
                        Name = $"Sinal fraco na {label}",
                        Match = new RuleMatch
                        {
                            ReaderIds = [antenna.ReaderId],
                            Antennas = [antenna.Antenna],
                            RssiBelowDbm = cutoff
                        }
                    }
            };
        }
    }

    private static double? FindCutoff(IReadOnlyCollection<TagOutcome> outcomes)
    {
        List<double> ghosts = outcomes
            .Where(outcome => outcome is { Ghost: true, Rssi: not null })
            .Select(outcome => outcome.Rssi!.Value)
            .Order()
            .ToList();
        List<double> confirmed = outcomes
            .Where(outcome => outcome is { Ghost: false, Rssi: not null })
            .Select(outcome => outcome.Rssi!.Value)
            .ToList();

        if (ghosts.Count == 0 || confirmed.Count == 0)
        {
            return null;
        }

        double cutoff = Math.Floor(ghosts[(int)((ghosts.Count - 1) * GhostCoverage)]) + 1;
        double loss = (double)confirmed.Count(rssi => rssi < cutoff) / confirmed.Count;

        return loss <= AcceptableLoss ? cutoff : null;
    }
}

/// <summary>
/// Compara cada antena com o próprio histórico: parou de ler enquanto as vizinhas
/// continuam, ou perdeu sinal.
/// </summary>
internal sealed class AntennaHealthDetector : IInsightDetector
{
    private const int RecentBuckets = 5;
    private const int MinActiveBuckets = 10;
    private const int MinReadsForSignal = 30;

    /// <summary>
    /// Leituras que a antena deveria ter feito, dada sua participação histórica.
    /// Zero leituras contra 20 esperadas não é acaso.
    /// </summary>
    private const double MinExpectedReads = 20;

    public IEnumerable<Finding> Detect(InsightContext context)
    {
        foreach (IGrouping<string, AntennaMonitor> reader in context.Antennas.GroupBy(antenna => antenna.ReaderId))
        {
            if (!context.IsOnline(reader.Key))
            {
                continue;
            }

            List<AntennaWindow> windows = reader
                .Select(antenna => AntennaWindow.From(antenna, context.Now, RecentBuckets))
                .ToList();
            double baselineReads = windows.Sum(window => (double)window.BaselineReads);
            int recentReads = windows.Sum(window => window.RecentReads);

            foreach (AntennaWindow window in windows.Where(window => window.ActiveBaselineBuckets >= MinActiveBuckets))
            {
                double expected = window.BaselineReads / baselineReads * recentReads;

                if (window.RecentReads == 0 && expected >= MinExpectedReads)
                {
                    yield return Silent(window, expected, context);
                }
                else if (WeakenedBy(window) >= context.Options.WeakSignalDropDb)
                {
                    yield return Weak(window);
                }
            }
        }
    }

    private static double WeakenedBy(AntennaWindow window)
    {
        bool enoughData = window is { BaselineRssi: not null, RecentRssi: not null }
            && window.BaselineReads >= MinReadsForSignal
            && window.RecentReads >= MinReadsForSignal;

        return enoughData ? window.BaselineRssi!.Value - window.RecentRssi!.Value : 0;
    }

    private static Finding Silent(AntennaWindow window, double expected, InsightContext context)
    {
        return new Finding
        {
            Key = $"{InsightKinds.AntennaSilent}:{window.ReaderId}:{window.Antenna}",
            Kind = InsightKinds.AntennaSilent,
            Severity = InsightSeverity.Critical,
            Title = $"Antena {window.Antenna} de {window.ReaderId} parou de ler",
            Message = $"Última leitura há {TextFormat.Duration(context.Now - window.LastReadAt)}. As outras antenas do leitor "
                + $"seguem ativas e, pelo histórico, esta já deveria ter feito cerca de {TextFormat.Number(expected)} leituras.",
            Recommendation = "Confira cabo, conector e se há algo novo bloqueando a antena.",
            Evidence = new Dictionary<string, object?>
            {
                ["readerId"] = window.ReaderId,
                ["antenna"] = window.Antenna,
                ["lastReadAt"] = window.LastReadAt,
                ["expectedReads"] = Math.Round(expected)
            }
        };
    }

    private static Finding Weak(AntennaWindow window)
    {
        double drop = WeakenedBy(window);

        return new Finding
        {
            Key = $"{InsightKinds.AntennaWeak}:{window.ReaderId}:{window.Antenna}",
            Kind = InsightKinds.AntennaWeak,
            Severity = InsightSeverity.Warning,
            Title = $"Sinal caindo na antena {window.Antenna} de {window.ReaderId}",
            Message = $"O sinal médio caiu {TextFormat.Number(drop, 1)} dB "
                + $"(de {TextFormat.Number(window.BaselineRssi!.Value)} para {TextFormat.Number(window.RecentRssi!.Value)} dBm).",
            Recommendation = "Pode ser conector oxidado, antena deslocada ou mudança no material que passa por ela. "
                + "Corrija antes que comece a perder tags.",
            Evidence = new Dictionary<string, object?>
            {
                ["readerId"] = window.ReaderId,
                ["antenna"] = window.Antenna,
                ["dropDb"] = Math.Round(drop, 1)
            }
        };
    }

    private sealed record AntennaWindow
    {
        public required string ReaderId { get; init; }
        public required int Antenna { get; init; }
        public required DateTimeOffset LastReadAt { get; init; }
        public required int BaselineReads { get; init; }
        public required int ActiveBaselineBuckets { get; init; }
        public required int RecentReads { get; init; }
        public required double? BaselineRssi { get; init; }
        public required double? RecentRssi { get; init; }

        public static AntennaWindow From(AntennaMonitor monitor, DateTimeOffset now, int recentBuckets)
        {
            // O último ponto ainda está em andamento e ficaria sempre baixo.
            List<TrafficPoint> complete = monitor.Traffic(now).SkipLast(1).ToList();
            List<TrafficPoint> recent = complete.TakeLast(recentBuckets).ToList();
            List<TrafficPoint> baseline = complete.SkipLast(recentBuckets).ToList();

            return new AntennaWindow
            {
                ReaderId = monitor.ReaderId,
                Antenna = monitor.Antenna,
                LastReadAt = monitor.LastReadAt,
                BaselineReads = baseline.Sum(point => point.Total),
                ActiveBaselineBuckets = baseline.Count(point => point.Total > 0),
                RecentReads = recent.Sum(point => point.Total),
                BaselineRssi = MeanRssi(baseline),
                RecentRssi = MeanRssi(recent)
            };
        }

        private static double? MeanRssi(List<TrafficPoint> points)
        {
            return points.Average(point => point.MeanRssi);
        }
    }
}

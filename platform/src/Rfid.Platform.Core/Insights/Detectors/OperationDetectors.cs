namespace Rfid.Platform.Core.Insights.Detectors;

internal sealed class ReaderDetector : IInsightDetector
{
    public IEnumerable<Finding> Detect(InsightContext context)
    {
        TimeSpan tolerance = TimeSpan.FromMinutes(context.Options.ReaderOfflineMinutes);

        foreach (ReaderStatus reader in context.Readers)
        {
            TimeSpan elapsed = context.Now - reader.Since;

            if (reader.State != ReaderState.Online && elapsed > tolerance)
            {
                yield return Offline(reader, elapsed);
            }

            if (reader.State == ReaderState.Online
                && reader.ClockSkewSeconds is { } skew
                && Math.Abs(skew) > context.Options.ClockSkewSeconds)
            {
                yield return Skewed(reader, skew);
            }
        }
    }

    private static Finding Offline(ReaderStatus reader, TimeSpan elapsed)
    {
        return new Finding
        {
            Key = $"{InsightKinds.ReaderOffline}:{reader.Id}",
            Kind = InsightKinds.ReaderOffline,
            Severity = InsightSeverity.Critical,
            Title = $"Leitor {reader.Id} fora do ar",
            Message = $"Sem conexão há {TextFormat.Duration(elapsed)}. "
                + (reader.Remote
                    ? "Se o edge estiver ligado, ele guarda as leituras e as envia quando a rede voltar. "
                    : "A plataforma segue tentando reconectar. ")
                + "As saídas das tags que estavam nele ficam congeladas, para não inventar movimento.",
            Recommendation = reader.Remote
                ? "Verifique a energia do leitor, se o rfid-edge está rodando e se ele alcança o endereço da central."
                : "Verifique energia, rede e se outro sistema tomou a conexão LLRP do leitor.",
            Evidence = new Dictionary<string, object?>
            {
                ["readerId"] = reader.Id,
                ["since"] = reader.Since,
                ["lastError"] = reader.LastError
            }
        };
    }

    private static Finding Skewed(ReaderStatus reader, double skew)
    {
        string direction = skew > 0 ? "atrasado" : "adiantado";

        return new Finding
        {
            Key = $"{InsightKinds.ClockSkew}:{reader.Id}",
            Kind = InsightKinds.ClockSkew,
            Severity = InsightSeverity.Info,
            Title = $"Relógio do leitor {reader.Id} {direction}",
            Message = $"O relógio está {TextFormat.Duration(TimeSpan.FromSeconds(Math.Abs(skew)))} {direction} "
                + "em relação à plataforma. Os eventos não são afetados, porque usam o relógio da plataforma.",
            Recommendation = "Configure NTP no leitor. Outros sistemas que leem o horário dele vão registrar a hora errada.",
            Evidence = new Dictionary<string, object?> { ["readerId"] = reader.Id, ["skewSeconds"] = Math.Round(skew, 1) }
        };
    }
}

internal sealed class DeliveryDetector : IInsightDetector
{
    public IEnumerable<Finding> Detect(InsightContext context)
    {
        DeliveryStatus delivery = context.External.Delivery;

        if (!delivery.Enabled)
        {
            yield break;
        }

        TimeSpan waiting = delivery.OldestPendingAt is null ? TimeSpan.Zero : context.Now - delivery.OldestPendingAt.Value;

        if (delivery.ConsecutiveFailures > 0 && waiting > TimeSpan.FromMinutes(context.Options.DeliveryStalledMinutes))
        {
            yield return new Finding
            {
                Key = InsightKinds.DeliveryFailing,
                Kind = InsightKinds.DeliveryFailing,
                Severity = InsightSeverity.Critical,
                Title = "A API externa não está recebendo",
                Message = $"{TextFormat.Count(delivery.Pending, "evento aguarda", "eventos aguardam")} envio há até "
                    + $"{TextFormat.Duration(waiting)}. Nada se perdeu: a fila fica em disco e é entregue em ordem quando a API voltar.",
                Recommendation = "Verifique a API de destino. Último erro: " + (delivery.LastError ?? "desconhecido") + ".",
                Evidence = new Dictionary<string, object?>
                {
                    ["pending"] = delivery.Pending,
                    ["consecutiveFailures"] = delivery.ConsecutiveFailures,
                    ["lastError"] = delivery.LastError
                }
            };
        }

        if (delivery.Rejected > 0)
        {
            yield return new Finding
            {
                Key = InsightKinds.DeliveryRejected,
                Kind = InsightKinds.DeliveryRejected,
                Severity = InsightSeverity.Warning,
                Title = TextFormat.Count(delivery.Rejected, "evento recusado", "eventos recusados") + " pela API externa",
                Message = "A API respondeu que o conteúdo é inválido. Os eventos foram separados para não travar os seguintes.",
                Recommendation = "Corrija a validação no destino e reenvie os recusados pelo painel ou por "
                    + "POST /api/v1/delivery/rejected/retry.",
                Evidence = new Dictionary<string, object?> { ["rejected"] = delivery.Rejected }
            };
        }
    }
}

/// <summary>
/// Compara a última hora cheia com a mesma hora em outros dias do mesmo tipo (útil ou fim de
/// semana). Usa mediana e MAD porque um único dia atípico não pode contaminar a referência.
/// </summary>
internal sealed class VolumeAnomalyDetector : IInsightDetector
{
    private const int HistoryDays = 28;
    private const int MinDays = 5;
    private const int MinDifference = 10;
    private const double MadToDeviation = 1.4826;

    public IEnumerable<Finding> Detect(InsightContext context)
    {
        IReadOnlyDictionary<DateTimeOffset, int> history = context.External.HourlyEntries;

        if (history.Count == 0)
        {
            yield break;
        }

        DateTimeOffset lastHour = context.External.LastFullHour;
        DateTimeOffset firstHour = history.Keys.Min();

        // Uma hora sem registro é um zero legítimo, desde que a plataforma já existisse.
        List<double> sameHour = Enumerable.Range(1, HistoryDays)
            .Select(day => lastHour.AddDays(-day))
            .Where(hour => hour >= firstHour && IsWeekend(hour) == IsWeekend(lastHour))
            .Select(hour => (double)history.GetValueOrDefault(hour))
            .ToList();

        if (sameHour.Count < MinDays)
        {
            yield break;
        }

        int observed = history.GetValueOrDefault(lastHour);
        double typical = Median(sameHour);
        double spread = MadToDeviation * Median(sameHour.Select(value => Math.Abs(value - typical)).ToList());
        double deviation = Math.Max(spread, Math.Max(1, Math.Sqrt(typical)));
        double score = (observed - typical) / deviation;

        if (Math.Abs(score) < context.Options.VolumeAnomalyScore || Math.Abs(observed - typical) < MinDifference)
        {
            yield break;
        }

        string direction = score > 0 ? "acima" : "abaixo";

        yield return new Finding
        {
            Key = InsightKinds.VolumeAnomaly,
            Kind = InsightKinds.VolumeAnomaly,
            Severity = InsightSeverity.Warning,
            Title = $"Movimento {direction} do normal",
            Message = $"Na última hora cheia entraram {TextFormat.Count(observed, "tag", "tags")}; "
                + $"neste horário o normal é {TextFormat.Number(typical)}.",
            Recommendation = score > 0
                ? "Confirme se havia operação extra prevista. Se não, procure leitura indevida ou tags demais no campo."
                : "Confirme se a operação parou. Se não parou, verifique posição das antenas e regras de ignore recentes.",
            Evidence = new Dictionary<string, object?>
            {
                ["hour"] = lastHour,
                ["observed"] = observed,
                ["typical"] = typical,
                ["score"] = Math.Round(score, 1),
                ["daysCompared"] = sameHour.Count
            }
        };
    }

    private static bool IsWeekend(DateTimeOffset hour)
    {
        return hour.ToLocalTime().DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    }

    private static double Median(List<double> values)
    {
        List<double> sorted = values.Order().ToList();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}

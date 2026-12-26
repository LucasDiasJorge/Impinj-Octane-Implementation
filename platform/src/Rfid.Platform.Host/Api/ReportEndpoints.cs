using Microsoft.AspNetCore.Http.HttpResults;
using Rfid.Platform.Host.Reports;

namespace Rfid.Platform.Host.Api;

public static class ReportEndpoints
{
    private static readonly TimeSpan MaxLength = TimeSpan.FromDays(366);

    public static void MapReports(this RouteGroupBuilder reports)
    {
        Map(reports, "/movement", "Entradas, mudanças de zona e saídas", (service, period, _) => service.Movement(period));
        Map(reports, "/flows", "Fluxos de negócio, como expedição e recebimento", (service, period, _) => service.Flows(period));
        Map(reports, "/dwell", "Quanto tempo as tags ficam em cada zona", (service, period, _) => service.Dwell(period));
        Map(reports, "/products", "Produtos e empresas vistos", (service, period, _) => service.Products(period));
        Map(reports, "/peaks", "Entradas por dia da semana e hora", (service, period, _) => service.Peaks(period));
        Map(reports, "/readers", "Tempo no ar dos leitores e uso de cada antena", (service, period, now) => service.Readers(period, now));
        Map(reports, "/filter", "O que o filtro de ignore descartou", (service, period, _) => service.Filter(period));
        Map(reports, "/delivery", "Entregas, falhas e atraso até a API externa", (service, period, _) => service.Delivery(period));
        Map(reports, "/insights", "O que a plataforma avisou", (service, period, _) => service.Insights(period));
    }

    private static void Map<T>(
        RouteGroupBuilder reports, string path, string summary, Func<ReportService, ReportPeriod, DateTimeOffset, T> build)
    {
        reports.MapGet(path, Results<Ok<T>, ValidationProblem> (
                ReportService service, TimeProvider time, DateTimeOffset? from, DateTimeOffset? to, int utcOffsetMinutes = 0) =>
            {
                DateTimeOffset now = time.GetUtcNow();
                DateTimeOffset end = to ?? now;
                DateTimeOffset start = from ?? end.AddDays(-1);

                if (start >= end || end - start > MaxLength)
                {
                    return Invalid("from", "O início deve vir antes do fim, e o período vai até 366 dias.");
                }

                return Math.Abs(utcOffsetMinutes) > 14 * 60
                    ? Invalid("utcOffsetMinutes", "Use de -840 a 840.")
                    : TypedResults.Ok(build(service, new ReportPeriod(start, end, TimeSpan.FromMinutes(utcOffsetMinutes)), now));
            })
            .WithSummary(summary)
            .WithDescription("Período de from até to (padrão: últimas 24 horas). Dias e horas seguem utcOffsetMinutes.");
    }

    private static ValidationProblem Invalid(string field, string message)
    {
        return TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
    }
}

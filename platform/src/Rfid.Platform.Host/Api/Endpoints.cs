using Microsoft.AspNetCore.Http.HttpResults;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Api;

public static class Endpoints
{
    private const int MaxPageSize = 1_000;
    private const int MaxRejectedListed = 200;
    private const int MaxAnalyticsHours = 24 * 30;

    public static void MapPlatformApi(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder api = app.MapGroup("/api/v1");

        MapMonitoring(api);
        api.MapGroup("/readers").WithTags("Leitores").MapReaders();
        api.MapGroup("/edge-releases").WithTags("Versões do edge").MapEdgeReleases();
        MapTags(api);
        MapRules(api.MapGroup("/rules").WithTags("Filtro de ignore"));
        MapInsights(api.MapGroup("/insights").WithTags("Insights"));
        MapDelivery(api.MapGroup("/delivery").WithTags("Entrega"));
        api.MapGroup("/reports").WithTags("Relatórios").MapReports();
        api.MapGroup("/settings").WithTags("Configurações").MapSettings();
    }

    private static void MapMonitoring(RouteGroupBuilder api)
    {
        api.MapGet("/overview", GetOverview)
            .WithTags("Monitoramento").WithSummary("Tudo que o painel mostra em uma chamada");

        api.MapGet("/analytics", (AnalyticsService analytics, int hours = 24) =>
                analytics.Build(Math.Clamp(hours, 1, MaxAnalyticsHours)))
            .WithTags("Monitoramento").WithSummary("Entradas por hora, permanência por zona e fluxos");
    }

    private static void MapTags(RouteGroupBuilder api)
    {
        api.MapGet("/tags", (PlatformEngine engine) => engine.GetPresentTags())
            .WithTags("Tags").WithSummary("Tags presentes agora");

        api.MapGet("/tags/{epc}", GetTag)
            .WithTags("Tags").WithSummary("Identidade, presença e histórico de uma tag");

        api.MapGet("/events", GetEvents)
            .WithTags("Tags").WithSummary("Log de eventos com cursor (after = nextCursor da página anterior)");
    }

    private static void MapRules(RouteGroupBuilder rules)
    {
        rules.MapGet("/", (RuleService service, PlatformEngine engine) =>
                service.List().Select(rule => new RuleView(rule, engine.GetRuleHits(rule.Id))))
            .WithSummary("Regras e quantas leituras cada uma pegou");

        rules.MapPost("/", Results<Created<IgnoreRule>, ValidationProblem> (RuleInput input, RuleService service) =>
            {
                IgnoreRule rule = input.ToRule();

                if (Invalid(rule) is { } problem)
                {
                    return problem;
                }

                IgnoreRule created = service.Create(rule);
                return TypedResults.Created($"/api/v1/rules/{created.Id}", created);
            })
            .WithSummary("Cria uma regra; vale a partir da próxima leitura");

        rules.MapPut("/{id}", Results<Ok<IgnoreRule>, NotFound, ValidationProblem> (string id, RuleInput input, RuleService service) =>
            {
                IgnoreRule rule = input.ToRule();

                if (Invalid(rule) is { } problem)
                {
                    return problem;
                }

                return service.Update(id, rule) is { } updated ? TypedResults.Ok(updated) : TypedResults.NotFound();
            })
            .WithSummary("Substitui uma regra");

        rules.MapDelete("/{id}", Results<NoContent, NotFound> (string id, RuleService service) =>
                service.Delete(id) ? TypedResults.NoContent() : TypedResults.NotFound())
            .WithSummary("Apaga uma regra");

        rules.MapPost("/preview", Results<Ok<RulePreview>, ValidationProblem> (RuleInput input, PlatformEngine engine) =>
            {
                IgnoreRule rule = input.ToRule() with { Name = "Simulação" };
                return Invalid(rule) is { } problem ? problem : TypedResults.Ok(engine.PreviewRule(rule));
            })
            .WithSummary("Mostra o que a regra pegaria nas últimas leituras, sem salvar");
    }

    private static void MapInsights(RouteGroupBuilder insights)
    {
        insights.MapGet("/", GetInsights).WithSummary("O que a plataforma percebeu (status: active, resolved, dismissed, applied)");

        insights.MapPost("/{id}/apply", Results<Ok<IgnoreRule>, NotFound, ProblemHttpResult> (
                string id, PlatformEngine engine, RuleService rules) =>
            {
                if (engine.FindInsight(id) is not { } insight)
                {
                    return TypedResults.NotFound();
                }

                if (insight.Status != InsightStatus.Active)
                {
                    return TypedResults.Problem("Este insight não está mais ativo.", statusCode: StatusCodes.Status409Conflict);
                }

                return rules.ApplySuggestion(insight) is { } rule
                    ? TypedResults.Ok(rule)
                    : TypedResults.Problem("Este insight não sugere uma regra.", statusCode: StatusCodes.Status409Conflict);
            })
            .WithSummary("Aceita a regra sugerida");

        insights.MapPost("/{id}/dismiss", Results<Ok<Insight>, NotFound> (
                string id, PlatformEngine engine, PlatformStore store, TimeProvider time) =>
            {
                if (engine.DismissInsight(id, time.GetUtcNow()) is not { } dismissed)
                {
                    return TypedResults.NotFound();
                }

                store.SaveInsight(dismissed);
                return TypedResults.Ok(dismissed);
            })
            .WithSummary("Silencia por um tempo (Insights:DismissHours)");
    }

    private static void MapDelivery(RouteGroupBuilder delivery)
    {
        delivery.MapGet("/", (DeliveryMonitor monitor) => monitor.Status)
            .WithSummary("Situação da fila de saída");

        delivery.MapGet("/rejected", (PlatformStore store) => store.GetRejected(MaxRejectedListed))
            .WithSummary("Eventos que a API externa recusou");

        delivery.MapPost("/rejected/retry", (PlatformStore store, DeliverySignal signal) =>
            {
                int count = store.RetryRejected();
                signal.Notify();
                return new { count };
            })
            .WithSummary("Devolve os recusados para a fila");

        delivery.MapDelete("/rejected", (PlatformStore store) => new { count = store.DiscardRejected() })
            .WithSummary("Desiste de entregar os recusados");
    }

    private static Overview GetOverview(
        PlatformEngine engine,
        PlatformStore store,
        ReadQueue queue,
        EdgeGateway edges,
        DeliveryMonitor delivery,
        TimeProvider time,
        LiveOptions options)
    {
        DateTimeOffset now = time.GetUtcNow();

        return new Overview
        {
            Site = options.Current.Site,
            Now = now,
            Totals = engine.GetTotals(),
            DroppedReads = queue.Dropped,
            EventsLast24Hours = store.CountByType(now.AddHours(-24)),
            Traffic = engine.GetTraffic(now),
            Readers = engine.GetReaders(),
            Edges = edges.List(),
            Antennas = engine.GetAntennas(now),
            Delivery = delivery.Status
        };
    }

    private static Results<Ok<TagDetail>, ValidationProblem> GetTag(string epc, PlatformEngine engine, PlatformStore store)
    {
        string normalized = HexText.Normalize(epc);

        if (!HexText.IsHex(normalized))
        {
            return TypedResults.ValidationProblem(Errors("epc", ["O EPC deve ser hexadecimal."]));
        }

        TagView? present = engine.FindPresentTag(normalized);
        IReadOnlyList<PlatformEvent> history = store.QueryEvents(new EventQuery { Epc = normalized, Latest = true });
        string? tid = present?.Presence.Tid ?? history.FirstOrDefault(entry => entry.Tid is not null)?.Tid;

        return TypedResults.Ok(new TagDetail(
            EpcDecoder.Decode(normalized), tid, TidDecoder.DescribeChip(tid), present?.Presence, history));
    }

    private static Results<Ok<EventPage>, ValidationProblem> GetEvents(
        PlatformStore store, long after = 0, int limit = 100, string? type = null, string? epc = null, bool latest = false)
    {
        if (type is not null && !EventTypes.All.Contains(type))
        {
            return TypedResults.ValidationProblem(Errors("type", [$"Use um destes: {string.Join(", ", EventTypes.All)}."]));
        }

        int pageSize = Math.Clamp(limit, 1, MaxPageSize);
        IReadOnlyList<PlatformEvent> events = store.QueryEvents(new EventQuery
        {
            After = after,
            Limit = pageSize + 1,
            Type = type,
            Epc = epc is null ? null : HexText.Normalize(epc),
            Latest = latest
        });

        List<PlatformEvent> page = events.Take(pageSize).ToList();
        long cursor = page.Count == 0 ? after : page.Max(platformEvent => platformEvent.Sequence);
        return TypedResults.Ok(new EventPage(page, cursor, events.Count > pageSize));
    }

    private static Results<Ok<IEnumerable<Insight>>, ValidationProblem> GetInsights(PlatformEngine engine, string? status = null)
    {
        IEnumerable<Insight> insights = engine.GetInsights();

        if (status is null)
        {
            return TypedResults.Ok(insights);
        }

        // O binding padrão de enum diferencia maiúsculas e recusaria o valor que a própria API devolve.
        return Enum.TryParse(status, ignoreCase: true, out InsightStatus wanted) && Enum.IsDefined(wanted)
            ? TypedResults.Ok(insights.Where(insight => insight.Status == wanted))
            : TypedResults.ValidationProblem(Errors("status", ["Use active, resolved, dismissed ou applied."]));
    }

    private static ValidationProblem? Invalid(IgnoreRule rule)
    {
        IReadOnlyList<string> errors = RuleValidator.Validate(rule);
        return errors.Count == 0 ? null : TypedResults.ValidationProblem(Errors("rule", errors));
    }

    private static Dictionary<string, string[]> Errors(string field, IEnumerable<string> messages)
    {
        return new Dictionary<string, string[]> { [field] = messages.ToArray() };
    }
}

public sealed record TagDetail(
    TagIdentity Identity,
    string? Tid,
    string? Chip,
    Core.Presence.PresentTag? Presence,
    IReadOnlyList<PlatformEvent> History);

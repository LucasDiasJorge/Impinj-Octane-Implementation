using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Host.Settings;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Api;

/// <summary>Um leitor: a configuração, a situação dele e, se for remoto, a do edge.</summary>
public sealed record ReaderDetail(string Id, ReaderOptions Options, ReaderStatus? Status, EdgeView? Edge);

/// <summary>A chave só aparece aqui, uma vez.</summary>
public sealed record IssuedKey(string ReaderId, string Key);

/// <summary>
/// Configuração de leitores um a um, para outro sistema comandar à distância. Num leitor remoto, a
/// mudança chega ao edge no próximo contato dele; <c>edge.configApplied</c> diz quando já vale lá.
/// </summary>
public static class ReaderEndpoints
{
    public static void MapReaders(this RouteGroupBuilder readers)
    {
        readers.MapGet("/", (PlatformEngine engine) => engine.GetReaders())
            .WithSummary("Situação de cada leitor");

        readers.MapGet("/{id}", Results<Ok<ReaderDetail>, NotFound> (string id, Lookup lookup) =>
                lookup.Find(id) is { } detail ? TypedResults.Ok(detail) : TypedResults.NotFound())
            .WithSummary("Configuração e situação de um leitor");

        readers.MapPut("/{id}", Results<Ok<ReaderDetail>, ValidationProblem> (
                string id, JsonElement body, SettingsService service, Lookup lookup) =>
            Answer(service.SaveReader(lookup.NameOf(id) ?? id, body, merge: false), id, lookup))
            .Accepts<ReaderOptions>("application/json")
            .WithSummary("Cadastra um leitor ou substitui a configuração inteira dele");

        readers.MapPatch("/{id}", Results<Ok<ReaderDetail>, NotFound, ValidationProblem> (
                string id, JsonElement body, SettingsService service, Lookup lookup) =>
            {
                if (lookup.NameOf(id) is not { } name)
                {
                    return TypedResults.NotFound();
                }

                return service.SaveReader(name, body, merge: true) is { Count: > 0 } errors
                    ? SettingsEndpoints.Problem(errors)
                    : TypedResults.Ok(lookup.Find(name)!);
            })
            .Accepts<ReaderOptions>("application/json", "application/merge-patch+json")
            .WithSummary("Muda só os campos enviados, como { \"txPowerDbm\": 27 }");

        readers.MapDelete("/{id}", Results<NoContent, NotFound, ValidationProblem> (string id, SettingsService service, Lookup lookup) =>
            {
                if (lookup.NameOf(id) is not { } name)
                {
                    return TypedResults.NotFound();
                }

                return service.DeleteReader(name) is { Count: > 0 } errors ? SettingsEndpoints.Problem(errors) : TypedResults.NoContent();
            })
            .WithSummary("Remove um leitor e a chave dele; o histórico continua");

        readers.MapPost("/{id}/key", Results<Ok<IssuedKey>, NotFound, ProblemHttpResult> (string id, EdgeKeys keys, Lookup lookup) =>
            {
                if (lookup.Find(id) is not { } detail)
                {
                    return TypedResults.NotFound();
                }

                return detail.Options.Connection == ReaderConnection.Edge
                    ? TypedResults.Ok(new IssuedKey(detail.Id, keys.Issue(detail.Id)))
                    : TypedResults.Problem("Só leitores remotos usam chave.", statusCode: StatusCodes.Status409Conflict);
            })
            .WithSummary("Gera a chave do edge. A anterior deixa de valer, e esta não é mostrada de novo");

        readers.MapDelete("/{id}/key", Results<NoContent, NotFound> (string id, EdgeKeys keys) =>
                keys.Revoke(id) ? TypedResults.NoContent() : TypedResults.NotFound())
            .WithSummary("Cancela a chave do edge");

        readers.MapPost("/{id}/retry-config", Results<Accepted, NotFound, ProblemHttpResult> (string id, EdgeGateway edges, Lookup lookup) =>
            {
                if (lookup.NameOf(id) is not { } name)
                {
                    return TypedResults.NotFound();
                }

                return edges.RetryConfig(name)
                    ? TypedResults.Accepted((string?)null)
                    : TypedResults.Problem("O edge não largou a configuração atual.", statusCode: StatusCodes.Status409Conflict);
            })
            .WithSummary("Insiste na configuração que o edge largou para voltar à anterior");

        readers.MapDelete("/{id}/update", Results<NoContent, NotFound> (string id, EdgeUpdates updates) =>
                updates.Cancel(id) ? TypedResults.NoContent() : TypedResults.NotFound())
            .WithSummary("Cancela a troca de versão pedida para o edge");
    }

    private static Results<Ok<ReaderDetail>, ValidationProblem> Answer(IReadOnlyList<OptionsError> errors, string id, Lookup lookup)
    {
        return errors.Count > 0 ? SettingsEndpoints.Problem(errors) : TypedResults.Ok(lookup.Find(id)!);
    }

    /// <summary>Procura um leitor sem diferenciar maiúsculas, como o resto da plataforma.</summary>
    public sealed class Lookup(LiveOptions options, PlatformEngine engine, EdgeGateway edges)
    {
        public string? NameOf(string id)
        {
            return options.Current.Readers.Keys.FirstOrDefault(name => name.Equals(id, StringComparison.OrdinalIgnoreCase));
        }

        public ReaderDetail? Find(string id)
        {
            return NameOf(id) is { } name
                ? new ReaderDetail(name, options.Current.Readers[name], engine.FindReader(name), edges.Find(name))
                : null;
        }
    }
}

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Rfid.Platform.Host.Edges;

namespace Rfid.Platform.Host.Api;

/// <param name="Readers">Vazio ou ausente vale para todos os leitores remotos.</param>
public sealed record InstallRequest(IReadOnlyList<string>? Readers);

/// <summary>Versões do edge guardadas na central e a instalação delas nos leitores.</summary>
public static class EdgeReleaseEndpoints
{
    private const long MaxPackageBytes = 512L << 20;

    public static void MapEdgeReleases(this RouteGroupBuilder releases)
    {
        releases.MapGet("/", (EdgeReleases store) => store.List())
            .WithSummary("Versões do edge guardadas na central");

        releases.MapPost("/", AddAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxPackageBytes))
            .Accepts<Stream>("application/zip")
            .WithSummary("Guarda um pacote gerado pelo dotnet publish do rfid-edge; o corpo é o próprio zip");

        releases.MapDelete("/{version}/{runtime}", Results<NoContent, NotFound, ProblemHttpResult> (
                string version, string runtime, EdgeReleases store, EdgeUpdates updates) =>
            {
                if (store.Find(version, runtime) is not { } release)
                {
                    return TypedResults.NotFound();
                }

                if (updates.IsWanted(release.Version))
                {
                    return TypedResults.Problem("Há leitores recebendo esta versão. Cancele a troca neles antes.",
                        statusCode: StatusCodes.Status409Conflict);
                }

                store.Remove(version, runtime);
                return TypedResults.NoContent();
            })
            .WithSummary("Apaga um pacote da central; os leitores que já usam a versão continuam com ela");

        releases.MapPost("/{version}/install", Results<Ok<IReadOnlyList<EdgeView>>, NotFound, ProblemHttpResult> (
                string version, [FromBody] InstallRequest? request, EdgeReleases store, EdgeUpdates updates, EdgeGateway edges) =>
            Install(version, request?.Readers, store, updates, edges))
            .WithSummary("Leva a versão aos leitores remotos, um por vez; o próximo só começa quando o anterior confirma");
    }

    private static async Task<Results<Ok<EdgeRelease>, ProblemHttpResult>> AddAsync(
        HttpRequest request, EdgeReleases store, CancellationToken cancellationToken)
    {
        try
        {
            return TypedResults.Ok(await store.AddAsync(request.Body, cancellationToken));
        }
        catch (InvalidDataException exception)
        {
            return TypedResults.Problem($"O pacote não foi aceito: {exception.Message}.", statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static Results<Ok<IReadOnlyList<EdgeView>>, NotFound, ProblemHttpResult> Install(
        string version, IReadOnlyList<string>? readerIds, EdgeReleases store, EdgeUpdates updates, EdgeGateway edges)
    {
        IReadOnlyList<EdgeRelease> packages = store.List()
            .Where(release => release.Version.Equals(version, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (packages.Count == 0)
        {
            return TypedResults.NotFound();
        }

        IReadOnlyList<EdgeView> remote = edges.List();
        IReadOnlyList<EdgeView> chosen = readerIds is { Count: > 0 }
            ? remote.Where(edge => readerIds.Contains(edge.ReaderId, StringComparer.OrdinalIgnoreCase)).ToList()
            : remote;

        if (chosen.Count == 0 || (readerIds is { Count: > 0 } && chosen.Count != readerIds.Distinct(StringComparer.OrdinalIgnoreCase).Count()))
        {
            return TypedResults.Problem("Escolha leitores cadastrados como remotos.", statusCode: StatusCodes.Status400BadRequest);
        }

        // De quem nunca falou não se sabe o aparelho; se faltar pacote, o contato dele dirá.
        List<string> missing = chosen
            .Where(edge => edge.Package is { } package && packages.All(release => release.Runtime != package.Runtime))
            .Select(edge => $"{edge.ReaderId} ({edge.Package!.Runtime})")
            .ToList();

        if (missing.Count > 0)
        {
            return TypedResults.Problem(
                $"Falta o pacote da versão {packages[0].Version} para o aparelho de {string.Join(", ", missing)}.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        updates.Request(packages[0].Version, chosen.Select(edge => edge.ReaderId));
        return TypedResults.Ok(edges.List());
    }
}

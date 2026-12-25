using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Readers;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Host.Api;

/// <summary>
/// Única rota que os edges usam. Fica fora de /api porque a chave é outra: a de um leitor só serve
/// para enviar as leituras dele.
/// </summary>
public static class EdgeEndpoints
{
    private const int MaxBodyBytes = 4 << 20;
    private const int MaxIdLength = 64;
    private const int MaxHexLength = 256;
    private const int MaxReadsInOne = 1_000_000;

    public static void MapEdgeSync(this IEndpointRouteBuilder app)
    {
        app.MapPost(EdgeProtocol.SyncPath, SyncAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .WithTags("Edge")
            .WithSummary("Contato do rfid-edge: entrega leituras e recebe configuração (chave do leitor em Authorization: Bearer)")
            .Accepts<EdgeSync>("application/json")
            .Produces<EdgeSyncReply>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    public static void MapEdgeDownloads(this IEndpointRouteBuilder app)
    {
        app.MapGet($"{EdgeProtocol.ReleasesPath}/{{sha256}}", Download)
            .WithTags("Edge")
            .WithSummary("Pacote de versão que a central ofereceu ao rfid-edge (chave do leitor em Authorization: Bearer)")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static IResult Download(HttpRequest request, string sha256, EdgeKeys keys, EdgeReleases releases)
    {
        if (keys.FindReader(ReadKey(request)) is null)
        {
            return Results.Problem("Chave de leitor inválida.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return releases.FindFile(sha256) is { } path
            ? Results.File(path, "application/zip", enableRangeProcessing: true)
            : Results.Problem("A central não tem este pacote.", statusCode: StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> SyncAsync(HttpContext context, EdgeKeys keys, EdgeGateway gateway, LiveOptions options)
    {
        // Antes do corpo: quem não tem chave não faz a central ler nada.
        if (keys.FindReader(ReadKey(context.Request)) is not { } readerId)
        {
            return Results.Problem("Chave de leitor inválida.", statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!options.Current.Readers.TryGetValue(readerId, out ReaderOptions? reader) || reader.Connection != ReaderConnection.Edge)
        {
            return Results.Problem($"O leitor {readerId} não está cadastrado como remoto.", statusCode: StatusCodes.Status409Conflict);
        }

        EdgeSync sync;

        try
        {
            sync = await context.Request.ReadFromJsonAsync<EdgeSync>(PlatformJson.Options, context.RequestAborted)
                ?? throw new JsonException("corpo vazio");
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            return Results.Problem("O corpo não tem o formato esperado.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (FindProblem(sync) is { } problem)
        {
            return Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest);
        }

        return await gateway.SyncAsync(readerId, sync, context.RequestAborted) is { } reply
            ? Results.Json(reply, PlatformJson.Options)
            : Results.Problem("A central não conseguiu gravar agora. Tente de novo.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static string? ReadKey(HttpRequest request)
    {
        string authorization = request.Headers.Authorization.ToString();
        return authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? authorization["Bearer ".Length..].Trim() : null;
    }

    /// <summary>O desserializador aceita nulo dentro de listas, e o edge pode ser de outra versão.</summary>
    private static string? FindProblem(EdgeSync sync)
    {
        if (sync.Edge is null || sync.Batches is null || sync.Batches.Any(batch => batch is null || batch.Reads is null))
        {
            return "Falta parte do conteúdo.";
        }

        if (new[]
            {
                sync.Edge.RejectedRevision, sync.Edge.ConfigError, sync.Edge.Health?.RestartReason, sync.Edge.Health?.StorageError,
                sync.Edge.Package?.Runtime, sync.Edge.Package?.Sha256, sync.Edge.Package?.Rejected?.Reason
            }.Any(text => text?.Length > EdgeProtocol.MaxTextLength))
        {
            return $"Um dos textos passa de {EdgeProtocol.MaxTextLength} caracteres.";
        }

        if (sync.Batches.Count > EdgeProtocol.MaxBatches || sync.Batches.Sum(batch => batch.Reads.Count) > EdgeProtocol.MaxReads)
        {
            return $"Envie no máximo {EdgeProtocol.MaxBatches} trechos e {EdgeProtocol.MaxReads} registros por vez.";
        }

        if (sync.Batches.Any(batch => batch.Id is not { Length: > 0 and <= MaxIdLength } || batch.Until < batch.From
            || batch.Error?.Length > EdgeProtocol.MaxTextLength))
        {
            return "Há um trecho sem identificação ou com o fim antes do começo.";
        }

        return sync.Batches.SelectMany(batch => batch.Reads).All(IsValid) ? null : "Há uma leitura com EPC, TID, antena ou contagem inválidos.";
    }

    private static bool IsValid(EdgeRead? read)
    {
        return read is not null
            && IsTagMemory(read.Epc)
            && (read.Tid is null || IsTagMemory(read.Tid))
            && read.Antenna is >= 0 and <= ushort.MaxValue
            && read.Count is > 0 and <= MaxReadsInOne
            && Math.Abs(read.At) <= TimeSpan.MillisecondsPerDay;
    }

    /// <summary>Já normalizado pelo edge: hexadecimal maiúsculo.</summary>
    private static bool IsTagMemory(string? text)
    {
        return text is { Length: > 0 and <= MaxHexLength } && HexText.IsHex(text) && text == HexText.Normalize(text);
    }
}

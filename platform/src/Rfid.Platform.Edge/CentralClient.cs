using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Rfid.Platform.Core;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

internal enum SyncOutcome
{
    Accepted,

    /// <summary>Rede fora ou central com problema: tentar de novo.</summary>
    Unreachable,

    /// <summary>A chave não vale: alguém precisa agir, mas as leituras continuam guardadas.</summary>
    Unauthorized,

    /// <summary>A central não quer mais este leitor por aqui: soltá-lo, porque ela mesma pode estar tentando se conectar.</summary>
    NotRemote,

    /// <summary>O conteúdo foi recusado e seria recusado de novo.</summary>
    Refused
}

internal sealed record SyncResult(SyncOutcome Outcome, EdgeSyncReply? Reply = null, string? Error = null);

internal interface ICentral
{
    Task<SyncResult> SendAsync(EdgeSync sync, CancellationToken cancellationToken);
}

internal sealed class CentralClient : ICentral, IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;

    public CentralClient(IOptions<EdgeOptions> options)
        : this(options, new SocketsHttpHandler
        {
            // Um redirecionamento transformaria o POST em GET e entregaria a chave a outro endereço.
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
    {
    }

    internal CentralClient(IOptions<EdgeOptions> options, HttpMessageHandler handler)
    {
        // A barra no fim mantém um prefixo de caminho, como https://empresa.com/rfid.
        string central = options.Value.CentralUrl.TrimEnd('/') + "/";

        _http = new HttpClient(handler) { BaseAddress = new Uri(central), Timeout = Timeout };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.Key.Trim());
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"rfid-edge/{Version}");
    }

    public static string Version { get; } = typeof(CentralClient).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";

    public async Task<SyncResult> SendAsync(EdgeSync sync, CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, EdgeProtocol.SyncPath.TrimStart('/')) { Content = Compress(sync) };
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);

            return response.StatusCode switch
            {
                HttpStatusCode.OK => new SyncResult(SyncOutcome.Accepted, await ReadReplyAsync(response, cancellationToken)),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new SyncResult(SyncOutcome.Unauthorized, Error: "a central não aceitou a chave (Edge:Key)"),
                HttpStatusCode.Conflict =>
                    new SyncResult(SyncOutcome.NotRemote, Error: "este leitor não está cadastrado como remoto na central"),
                HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge =>
                    new SyncResult(SyncOutcome.Refused, Error: $"a central recusou o conteúdo ({(int)response.StatusCode})"),
                _ => new SyncResult(SyncOutcome.Unreachable, Error: $"a central respondeu {(int)response.StatusCode}")
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            string error = exception is OperationCanceledException ? $"sem resposta em {Timeout.TotalSeconds:F0} s" : exception.Message;
            return new SyncResult(SyncOutcome.Unreachable, Error: error);
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }

    private static ByteArrayContent Compress(EdgeSync sync)
    {
        using MemoryStream buffer = new();

        using (GZipStream gzip = new(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, sync, PlatformJson.Options);
        }

        ByteArrayContent content = new(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        return content;
    }

    private static async Task<EdgeSyncReply> ReadReplyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync<EdgeSyncReply>(body, PlatformJson.Options, cancellationToken)
            ?? throw new JsonException("resposta vazia");
    }
}

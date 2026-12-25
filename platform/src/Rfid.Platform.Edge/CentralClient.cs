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

internal sealed record SyncResult(SyncOutcome Outcome, CentralReply? Reply = null, string? Error = null);

/// <param name="ConfigError">A central mandou uma configuração que este edge não entende.</param>
internal sealed record CentralReply(
    EdgeConfig? Config = null, bool RetryConfig = false, string? ConfigError = null, EdgeUpdateOffer? Update = null);

internal interface ICentral
{
    Task<SyncResult> SendAsync(EdgeSync sync, CancellationToken cancellationToken);

    /// <summary>Baixa um pacote de versão.</summary>
    Task DownloadAsync(string sha256, Stream destination, CancellationToken cancellationToken);
}

internal sealed class CentralClient : ICentral, IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>O pacote pode demorar em rede lenta; o que não pode é parar de chegar.</summary>
    private static readonly TimeSpan DownloadStall = TimeSpan.FromSeconds(30);

    private const int CopyBufferBytes = 64 << 10;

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

        _http = new HttpClient(handler) { BaseAddress = new Uri(central), Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.Key.Trim());
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"rfid-edge/{Version}");
    }

    public static string Version { get; } = typeof(CentralClient).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";

    public async Task<SyncResult> SendAsync(EdgeSync sync, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, EdgeProtocol.SyncPath.TrimStart('/')) { Content = Compress(sync) };
            using HttpResponseMessage response = await _http.SendAsync(request, limit.Token);

            return response.StatusCode switch
            {
                HttpStatusCode.OK => new SyncResult(SyncOutcome.Accepted, await ReadReplyAsync(response, limit.Token)),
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

    public async Task DownloadAsync(string sha256, Stream destination, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(DownloadStall);

        try
        {
            using HttpResponseMessage response = await _http.GetAsync(
                $"{EdgeProtocol.ReleasesPath.TrimStart('/')}/{sha256}", HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();

            await using Stream body = await response.Content.ReadAsStreamAsync(limit.Token);
            byte[] buffer = new byte[CopyBufferBytes];

            while (await body.ReadAsync(buffer, limit.Token) is > 0 and int count)
            {
                await destination.WriteAsync(buffer.AsMemory(0, count), limit.Token);
                limit.CancelAfter(DownloadStall);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException($"o pacote parou de chegar por {DownloadStall.TotalSeconds:F0} s");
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

    /// <summary>
    /// Lê cada parte por si. Uma central mais nova pode mandar algo que este edge não entende: isso
    /// não pode travar a entrega das leituras nem impedir a atualização, que é o que resolveria.
    /// </summary>
    private static async Task<CentralReply> ReadReplyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using JsonDocument reply = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        JsonElement root = reply.RootElement;

        (EdgeConfig? config, string? configError) = Read<EdgeConfig>(root, "config");
        (EdgeUpdateOffer? update, _) = Read<EdgeUpdateOffer>(root, "update");
        bool retry = root.TryGetProperty("retryConfig", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
        return new CentralReply(config, retry, configError, update);
    }

    private static (T? Value, string? Error) Read<T>(JsonElement reply, string name) where T : class
    {
        if (!reply.TryGetProperty(name, out JsonElement part) || part.ValueKind == JsonValueKind.Null)
        {
            return (null, null);
        }

        try
        {
            return (part.Deserialize<T>(PlatformJson.Options), null);
        }
        catch (JsonException exception)
        {
            return (null, $"este edge não entende o que a central mandou em {exception.Path ?? name}: atualize o edge");
        }
    }
}

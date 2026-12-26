using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Rfid.Platform.Host.Configuration;

namespace Rfid.Platform.Host.Api;

/// <summary>
/// Protege a API. Com chave configurada, exige a chave. Sem chave, atende só a própria máquina:
/// esquecer de configurar nunca deixa a API aberta na rede.
/// </summary>
public sealed class ApiAccessMiddleware
{
    public const string KeyHeader = "X-Api-Key";

    private readonly RequestDelegate _next;
    private readonly byte[]? _keyHash;

    public ApiAccessMiddleware(RequestDelegate next, IOptions<PlatformOptions> options)
    {
        string? key = options.Value.Api.Key;

        _next = next;
        _keyHash = string.IsNullOrWhiteSpace(key) ? null : Hash(key);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        string? refusal = _keyHash is null ? CheckLocal(context.Request) : CheckKey(context.Request, _keyHash);

        if (refusal is null)
        {
            await _next(context);
            return;
        }

        await Results.Problem(refusal, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
    }

    private static string? CheckKey(HttpRequest request, byte[] expectedHash)
    {
        string? provided = request.Headers[KeyHeader];
        string authorization = request.Headers.Authorization.ToString();

        if (string.IsNullOrEmpty(provided) && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            provided = authorization["Bearer ".Length..].Trim();
        }

        bool valid = !string.IsNullOrEmpty(provided)
            && CryptographicOperations.FixedTimeEquals(Hash(provided), expectedHash);

        return valid ? null : $"Informe a chave da API no cabeçalho {KeyHeader}.";
    }

    private static string? CheckLocal(HttpRequest request)
    {
        IPAddress? remote = request.HttpContext.Connection.RemoteIpAddress;

        if (remote is null || !IPAddress.IsLoopback(remote))
        {
            return "Sem Platform:Api:Key configurada, a API só atende a própria máquina.";
        }

        // Sem estas duas checagens, um site aberto no navegador desta máquina poderia usar a API.
        if (!IsLocalHost(request.Host.Host))
        {
            return "Acesse por localhost ou configure Platform:Api:Key.";
        }

        string origin = request.Headers.Origin.ToString();
        bool foreignOrigin = origin.Length > 0
            && !(Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) && IsLocalHost(uri.Host));

        return foreignOrigin ? "Origem não permitida." : null;
    }

    private static bool IsLocalHost(string host)
    {
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? address) && IPAddress.IsLoopback(address));
    }

    private static byte[] Hash(string value)
    {
        return SHA256.HashData(Encoding.UTF8.GetBytes(value));
    }
}

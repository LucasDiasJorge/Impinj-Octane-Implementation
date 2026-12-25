using System.Net;
using System.Text;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;

namespace Rfid.Platform.Host.Delivery;

public enum DeliveryOutcome
{
    Delivered,

    /// <summary>A API nunca vai aceitar este conteúdo.</summary>
    Rejected,

    /// <summary>Falha temporária ou de configuração: vale tentar de novo.</summary>
    Retry
}

public readonly record struct DeliveryAttempt(DeliveryOutcome Outcome, string? Error = null, TimeSpan? RetryAfter = null);

/// <summary>Uma requisição à API externa, usada tanto na entrega quanto no teste do painel.</summary>
public sealed class DeliveryClient
{
    public const string HttpClientName = "delivery";

    private const int MaxErrorLength = 300;

    private readonly IHttpClientFactory _httpClients;
    private readonly TimeProvider _time;

    public DeliveryClient(IHttpClientFactory httpClients, TimeProvider time)
    {
        _httpClients = httpClients;
        _time = time;
    }

    public async Task<DeliveryAttempt> PostAsync(
        DeliveryOptions delivery,
        string site,
        string deliveryId,
        IReadOnlyList<PlatformEvent> events,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = BuildRequest(delivery, site, deliveryId, events);

        try
        {
            using HttpClient client = _httpClients.CreateClient(HttpClientName);
            client.Timeout = TimeSpan.FromSeconds(delivery.TimeoutSeconds);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return new DeliveryAttempt(DeliveryOutcome.Delivered);
            }

            string error = await DescribeAsync(response, cancellationToken);

            return IsContentRejection(response.StatusCode)
                ? new DeliveryAttempt(DeliveryOutcome.Rejected, error)
                : new DeliveryAttempt(DeliveryOutcome.Retry, error, RetryAfter(response, delivery));
        }
        catch (HttpRequestException exception)
        {
            return new DeliveryAttempt(DeliveryOutcome.Retry, exception.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new DeliveryAttempt(DeliveryOutcome.Retry, $"sem resposta em {delivery.TimeoutSeconds} s");
        }
    }

    private HttpRequestMessage BuildRequest(
        DeliveryOptions delivery, string site, string deliveryId, IReadOnlyList<PlatformEvent> events)
    {
        string body = PayloadFormatter.Format(delivery.Format, site, deliveryId, events);

        HttpRequestMessage request = new(HttpMethod.Post, delivery.Url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", deliveryId);

        foreach ((string name, string value) in delivery.Headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        if (!string.IsNullOrEmpty(delivery.SigningSecret))
        {
            long now = _time.GetUtcNow().ToUnixTimeSeconds();
            request.Headers.TryAddWithoutValidation(
                "X-Rfid-Signature", PayloadFormatter.Sign(delivery.SigningSecret, now, body));
        }

        return request;
    }

    /// <summary>
    /// Só estes códigos dizem "este conteúdo nunca vai ser aceito". Um 401 ou 404 é erro de
    /// configuração: descartar eventos por causa dele perderia dados.
    /// </summary>
    private static bool IsContentRejection(HttpStatusCode status)
    {
        return status is HttpStatusCode.BadRequest
            or HttpStatusCode.RequestEntityTooLarge
            or HttpStatusCode.UnprocessableEntity;
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response, DeliveryOptions delivery)
    {
        TimeSpan? requested = response.Headers.RetryAfter?.Delta
            ?? (response.Headers.RetryAfter?.Date - _time.GetUtcNow());

        if (requested is null || requested <= TimeSpan.Zero)
        {
            return null;
        }

        TimeSpan limit = TimeSpan.FromSeconds(delivery.MaxBackoffSeconds);
        return requested < limit ? requested : limit;
    }

    private static async Task<string> DescribeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        string detail = body.Length > MaxErrorLength ? body[..MaxErrorLength] : body;
        return $"HTTP {(int)response.StatusCode} {detail}".Trim();
    }
}

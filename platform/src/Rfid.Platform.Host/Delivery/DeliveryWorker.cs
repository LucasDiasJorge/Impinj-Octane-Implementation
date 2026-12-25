using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Delivery;

/// <summary>
/// Entrega a fila de saída à API externa: em ordem, em lotes, ao menos uma vez.
/// Falha temporária segura a fila e espera; conteúdo recusado é isolado para não travar o resto.
/// </summary>
public sealed class DeliveryWorker : BackgroundService
{
    public const string HttpClientName = "delivery";

    private const int MaxErrorLength = 300;

    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);

    private readonly PlatformStore _store;
    private readonly DeliveryMonitor _monitor;
    private readonly DeliverySignal _signal;
    private readonly IHttpClientFactory _httpClients;
    private readonly PlatformOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<DeliveryWorker> _logger;

    public DeliveryWorker(
        PlatformStore store,
        DeliveryMonitor monitor,
        DeliverySignal signal,
        IHttpClientFactory httpClients,
        IOptions<PlatformOptions> options,
        TimeProvider time,
        ILogger<DeliveryWorker> logger)
    {
        _store = store;
        _monitor = monitor;
        _signal = signal;
        _httpClients = httpClients;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Delivery.IsEnabled)
        {
            _logger.LogInformation("Entrega desligada: Platform:Delivery:Url está vazio. Os eventos seguem disponíveis em /api/v1/events.");
            return;
        }

        int failures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                IReadOnlyList<PlatformEvent> batch = _store.PeekOutbox(_options.Delivery.BatchSize);

                if (batch.Count == 0)
                {
                    await _signal.WaitAsync(stoppingToken);
                    continue;
                }

                Attempt attempt = await DeliverAsync(batch, stoppingToken);

                if (attempt.Outcome != Outcome.Retry)
                {
                    failures = 0;
                    continue;
                }

                TimeSpan delay = attempt.RetryAfter ?? Backoff(failures);
                failures++;
                _monitor.RecordFailure(attempt.Error!, _time.GetUtcNow() + delay);
                _logger.LogWarning("Entrega falhou: {Error}. Nova tentativa em {Delay:F0} s.", attempt.Error, delay.TotalSeconds);
                await Task.Delay(delay, _time, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Erro inesperado na entrega.");
                await Task.Delay(InitialBackoff, _time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>
    /// Se o lote for recusado pelo conteúdo, divide ao meio até achar o evento que a API não aceita.
    /// </summary>
    private async Task<Attempt> DeliverAsync(IReadOnlyList<PlatformEvent> batch, CancellationToken cancellationToken)
    {
        Attempt attempt = await PostAsync(batch, cancellationToken);

        if (attempt.Outcome == Outcome.Delivered)
        {
            _store.MarkDelivered(batch.Select(platformEvent => platformEvent.Sequence));
            _monitor.RecordSuccess(batch.Count, _time.GetUtcNow());
            return attempt;
        }

        if (attempt.Outcome == Outcome.Retry)
        {
            return attempt;
        }

        if (batch.Count == 1)
        {
            _store.MarkRejected(batch[0].Sequence, attempt.Error!);
            _logger.LogWarning("Evento {Id} recusado pela API externa: {Error}", batch[0].Id, attempt.Error);
            return attempt;
        }

        int middle = batch.Count / 2;
        Attempt firstHalf = await DeliverAsync(batch.Take(middle).ToList(), cancellationToken);

        return firstHalf.Outcome == Outcome.Retry
            ? firstHalf
            : await DeliverAsync(batch.Skip(middle).ToList(), cancellationToken);
    }

    private async Task<Attempt> PostAsync(IReadOnlyList<PlatformEvent> batch, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = BuildRequest(batch);

        try
        {
            using HttpClient client = _httpClients.CreateClient(HttpClientName);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return new Attempt(Outcome.Delivered);
            }

            string error = await DescribeAsync(response, cancellationToken);

            return IsContentRejection(response.StatusCode)
                ? new Attempt(Outcome.Rejected, error)
                : new Attempt(Outcome.Retry, error, RetryAfter(response));
        }
        catch (HttpRequestException exception)
        {
            return new Attempt(Outcome.Retry, exception.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Attempt(Outcome.Retry, $"sem resposta em {_options.Delivery.TimeoutSeconds} s");
        }
    }

    private HttpRequestMessage BuildRequest(IReadOnlyList<PlatformEvent> batch)
    {
        DeliveryOptions delivery = _options.Delivery;

        // Mesmo lote, mesmo identificador: repetir o envio não muda a chave de idempotência.
        string deliveryId = $"{_options.Site}-{batch[0].Sequence}-{batch[^1].Sequence}";
        string body = PayloadFormatter.Format(delivery.Format, _options.Site, deliveryId, batch);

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

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        TimeSpan? requested = response.Headers.RetryAfter?.Delta
            ?? (response.Headers.RetryAfter?.Date - _time.GetUtcNow());

        if (requested is null || requested <= TimeSpan.Zero)
        {
            return null;
        }

        TimeSpan limit = TimeSpan.FromSeconds(_options.Delivery.MaxBackoffSeconds);
        return requested < limit ? requested : limit;
    }

    private TimeSpan Backoff(int failures)
    {
        double exponential = InitialBackoff.TotalSeconds * Math.Pow(2, Math.Min(failures, 20));
        double capped = Math.Min(exponential, _options.Delivery.MaxBackoffSeconds);

        // Variação aleatória evita que vários leitores voltem a bater na API no mesmo instante.
        return TimeSpan.FromSeconds(capped * (0.5 + (Random.Shared.NextDouble() / 2)));
    }

    private static async Task<string> DescribeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        string detail = body.Length > MaxErrorLength ? body[..MaxErrorLength] : body;
        return $"HTTP {(int)response.StatusCode} {detail}".Trim();
    }

    private enum Outcome
    {
        Delivered,
        Rejected,
        Retry
    }

    private readonly record struct Attempt(Outcome Outcome, string? Error = null, TimeSpan? RetryAfter = null);
}

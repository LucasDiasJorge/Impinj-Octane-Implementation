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
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);

    private readonly PlatformStore _store;
    private readonly DeliveryMonitor _monitor;
    private readonly DeliverySignal _signal;
    private readonly DeliveryClient _client;
    private readonly LiveOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<DeliveryWorker> _logger;

    public DeliveryWorker(
        PlatformStore store,
        DeliveryMonitor monitor,
        DeliverySignal signal,
        DeliveryClient client,
        LiveOptions options,
        TimeProvider time,
        ILogger<DeliveryWorker> logger)
    {
        _store = store;
        _monitor = monitor;
        _signal = signal;
        _client = client;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Current.Delivery.IsEnabled)
        {
            _logger.LogInformation("Entrega desligada: Platform:Delivery:Url está vazio. Os eventos seguem disponíveis em /api/v1/events.");
        }

        int failures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            // Lido antes das opções: uma troca de configuração daqui em diante encerra a espera.
            Task restart = _signal.NextRestart;
            PlatformOptions options = _options.Current;

            try
            {
                IReadOnlyList<PlatformEvent> batch = options.Delivery.IsEnabled ? TakeBatch(options.Delivery) : [];

                if (batch.Count == 0)
                {
                    await _signal.WaitAsync(stoppingToken);
                    continue;
                }

                DeliveryAttempt attempt = await DeliverAsync(options, batch, stoppingToken);

                if (attempt.Outcome != DeliveryOutcome.Retry)
                {
                    failures = 0;
                    continue;
                }

                TimeSpan delay = attempt.RetryAfter ?? Backoff(failures, options.Delivery);
                failures++;
                _monitor.RecordFailure(attempt.Error!, _time.GetUtcNow(), delay);
                _logger.LogWarning("Entrega falhou: {Error}. Nova tentativa em {Delay:F0} s.", attempt.Error, delay.TotalSeconds);

                if (await WaitOrRestartAsync(delay, restart, stoppingToken))
                {
                    failures = 0;
                }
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
    /// Próximo lote. O que já estava na fila e deixou de interessar com a configuração atual
    /// sai sem ser enviado.
    /// </summary>
    private IReadOnlyList<PlatformEvent> TakeBatch(DeliveryOptions delivery)
    {
        while (true)
        {
            IReadOnlyList<PlatformEvent> queued = _store.PeekOutbox(delivery.BatchSize);
            List<PlatformEvent> unwanted = queued.Where(platformEvent => !delivery.ShouldDeliver(platformEvent)).ToList();

            if (unwanted.Count == 0)
            {
                return queued;
            }

            _store.RemoveFromOutbox(unwanted.Select(platformEvent => platformEvent.Sequence));
            _logger.LogInformation("{Count} eventos saíram da fila: o tipo deles não é mais enviado.", unwanted.Count);
        }
    }

    /// <summary>Verdadeiro se a espera terminou porque a configuração mudou.</summary>
    private async Task<bool> WaitOrRestartAsync(TimeSpan delay, Task restart, CancellationToken cancellationToken)
    {
        using CancellationTokenSource finished = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task first = await Task.WhenAny(Task.Delay(delay, _time, finished.Token), restart);
        await finished.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return first == restart;
    }

    /// <summary>
    /// Se o lote for recusado pelo conteúdo, divide ao meio até achar o evento que a API não aceita.
    /// </summary>
    private async Task<DeliveryAttempt> DeliverAsync(
        PlatformOptions options, IReadOnlyList<PlatformEvent> batch, CancellationToken cancellationToken)
    {
        // Mesmo lote, mesmo identificador: repetir o envio não muda a chave de idempotência.
        string deliveryId = $"{options.Site}-{batch[0].Sequence}-{batch[^1].Sequence}";
        DeliveryAttempt attempt = await _client.PostAsync(options.Delivery, options.Site, deliveryId, batch, cancellationToken);

        if (attempt.Outcome == DeliveryOutcome.Delivered)
        {
            _store.RemoveFromOutbox(batch.Select(platformEvent => platformEvent.Sequence));
            _monitor.RecordSuccess(batch, _time.GetUtcNow());
            return attempt;
        }

        if (attempt.Outcome == DeliveryOutcome.Retry)
        {
            return attempt;
        }

        if (batch.Count == 1)
        {
            _store.MarkRejected(batch[0].Sequence, attempt.Error!);
            _monitor.RecordRejection(_time.GetUtcNow());
            _logger.LogWarning("Evento {Id} recusado pela API externa: {Error}", batch[0].Id, attempt.Error);
            return attempt;
        }

        int middle = batch.Count / 2;
        DeliveryAttempt firstHalf = await DeliverAsync(options, batch.Take(middle).ToList(), cancellationToken);

        return firstHalf.Outcome == DeliveryOutcome.Retry
            ? firstHalf
            : await DeliverAsync(options, batch.Skip(middle).ToList(), cancellationToken);
    }

    private static TimeSpan Backoff(int failures, DeliveryOptions delivery)
    {
        double exponential = InitialBackoff.TotalSeconds * Math.Pow(2, Math.Min(failures, 20));
        double capped = Math.Min(exponential, delivery.MaxBackoffSeconds);

        // Variação aleatória evita que vários leitores voltem a bater na API no mesmo instante.
        return TimeSpan.FromSeconds(capped * (0.5 + (Random.Shared.NextDouble() / 2)));
    }
}

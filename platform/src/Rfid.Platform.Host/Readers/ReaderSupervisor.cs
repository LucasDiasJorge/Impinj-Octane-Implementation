using Microsoft.Extensions.Options;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Pipeline;

namespace Rfid.Platform.Host.Readers;

/// <summary>
/// Mantém cada leitor conectado, reconectando com espera crescente. A queda de um não afeta os outros.
/// </summary>
public sealed class ReaderSupervisor : BackgroundService
{
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    /// <summary>Conexão que durou isso é saudável: a próxima queda recomeça da espera inicial.</summary>
    private static readonly TimeSpan HealthyAfter = TimeSpan.FromMinutes(1);

    private readonly PlatformOptions _options;
    private readonly PlatformEngine _engine;
    private readonly ReadQueue _queue;
    private readonly EventLog _events;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ReaderSupervisor> _logger;

    public ReaderSupervisor(
        IOptions<PlatformOptions> options,
        PlatformEngine engine,
        ReadQueue queue,
        EventLog events,
        TimeProvider time,
        ILoggerFactory loggerFactory)
    {
        _options = options.Value;
        _engine = engine;
        _queue = queue;
        _events = events;
        _time = time;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ReaderSupervisor>();
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.Readers.Count == 0)
        {
            _logger.LogWarning("Nenhum leitor em Platform:Readers. Para ver a plataforma sem hardware, use o perfil Demo.");
        }

        return Task.WhenAll(_options.Readers.Select(reader => SuperviseAsync(reader.Key, reader.Value, stoppingToken)));
    }

    private async Task SuperviseAsync(string id, ReaderOptions options, CancellationToken cancellationToken)
    {
        IReaderSource source = CreateSource(id, options);
        TimeSpan backoff = InitialBackoff;
        _engine.RegisterReader(id, Describe(options), _time.GetUtcNow());

        while (!cancellationToken.IsCancellationRequested)
        {
            DateTimeOffset? connectedAt = null;
            string error = "conexão encerrada";

            try
            {
                await source.RunAsync(
                    () =>
                    {
                        connectedAt = _time.GetUtcNow();
                        SetState(id, ReaderState.Online);
                        _logger.LogInformation("Leitor {Reader} conectado.", id);
                    },
                    _queue.Add,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            SetState(id, ReaderState.Offline, error);

            if (_time.GetUtcNow() - connectedAt >= HealthyAfter)
            {
                backoff = InitialBackoff;
            }

            _logger.LogWarning("Leitor {Reader} fora do ar: {Error}. Nova tentativa em {Delay} s.", id, error, backoff.TotalSeconds);

            try
            {
                await Task.Delay(backoff, _time, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            backoff = backoff * 2 < MaxBackoff ? backoff * 2 : MaxBackoff;
        }
    }

    private void SetState(string id, ReaderState state, string? error = null)
    {
        _events.Publish(_engine.SetReaderState(id, state, _time.GetUtcNow(), error));
    }

    private IReaderSource CreateSource(string id, ReaderOptions options)
    {
        return options.Type switch
        {
            ReaderSourceType.Simulator => new SimulatedReaderSource(id, options, _time),
            _ => new OctaneReaderSource(id, options, _time, _loggerFactory.CreateLogger<OctaneReaderSource>())
        };
    }

    private static string Describe(ReaderOptions options)
    {
        return options.Type == ReaderSourceType.Simulator ? "simulador" : options.Hostname;
    }
}

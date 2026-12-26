using Impinj.Helpers;
using Microsoft.Extensions.Logging;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Readers;

/// <summary>Mantém um leitor conectado até ser cancelado, reconectando com espera crescente.</summary>
public sealed class ReaderLoop
{
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    /// <summary>Conexão que durou isso é saudável: a próxima queda recomeça da espera inicial.</summary>
    private static readonly TimeSpan HealthyAfter = TimeSpan.FromMinutes(1);

    private readonly string _id;
    private readonly IReaderSource _source;
    private readonly TimeProvider _time;
    private readonly ILogger<ReaderLoop> _logger;

    public ReaderLoop(string id, ReaderOptions options, TimeProvider time, ILoggerFactory loggerFactory)
    {
        _id = id;
        _time = time;
        _logger = loggerFactory.CreateLogger<ReaderLoop>();
        _source = options.Type switch
        {
            ReaderSourceType.Simulator => new SimulatedReaderSource(id, options, time),
            _ => new OctaneReaderSource(id, options, time, loggerFactory.CreateLogger<OctaneReaderSource>())
        };
    }

    /// <summary>Falha se o SDK da Impinj não carrega neste sistema. Não abre conexão.</summary>
    public static void CheckDependencies()
    {
        using ReaderSession session = new();
    }

    public async Task RunAsync(
        Action onOnline, Action<string> onOffline, Action<TagRead> onRead, CancellationToken cancellationToken)
    {
        TimeSpan backoff = InitialBackoff;

        while (!cancellationToken.IsCancellationRequested)
        {
            long? connectedAt = null;
            string error = "conexão encerrada";

            try
            {
                await _source.RunAsync(
                    () =>
                    {
                        connectedAt = _time.GetTimestamp();
                        onOnline();
                        _logger.LogInformation("Leitor {Reader} conectado.", _id);
                    },
                    onRead,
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

            onOffline(error);

            if (connectedAt is { } since && _time.GetElapsedTime(since) >= HealthyAfter)
            {
                backoff = InitialBackoff;
            }

            _logger.LogWarning("Leitor {Reader} fora do ar: {Error}. Nova tentativa em {Delay} s.", _id, error, backoff.TotalSeconds);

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
}

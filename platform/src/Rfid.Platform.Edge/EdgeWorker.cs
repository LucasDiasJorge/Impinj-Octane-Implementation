using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <summary>
/// Junta as peças: o leitor alimenta a linha do tempo, que a cada janela vira um trecho na fila de
/// saída. Em paralelo, outra tarefa esvazia a fila para a central e aplica o que ela responder.
/// </summary>
internal sealed class EdgeWorker : BackgroundService
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FarewellLimit = TimeSpan.FromSeconds(5);

    private readonly SessionClock _clock;
    private readonly ICentral _central;
    private readonly ILogger<EdgeWorker> _logger;
    private readonly EdgeOptions _options;
    private readonly ConfigFile _file;
    private readonly LocalFilter _filter = new();
    private readonly Outbox _outbox;
    private readonly ReadTimeline _timeline;
    private readonly ReaderRunner _reader;
    private readonly FileStream _dataLock;

    private TimeSpan _window = TimeSpan.FromSeconds(1);
    private string? _revision;
    private string? _configError;
    private SyncOutcome? _lastOutcome;

    public EdgeWorker(
        SessionClock clock,
        ICentral central,
        IOptions<EdgeOptions> options,
        IHostEnvironment environment,
        ILoggerFactory loggerFactory)
    {
        _clock = clock;
        _central = central;
        _options = options.Value;
        _logger = loggerFactory.CreateLogger<EdgeWorker>();

        string data = _options.ResolveDataPath(environment);
        Outbox.CreateDirectory(data);
        _dataLock = LockData(data);
        _file = new ConfigFile(data, loggerFactory.CreateLogger<ConfigFile>());
        _outbox = new Outbox(Path.Combine(data, "leituras"), loggerFactory.CreateLogger<Outbox>());
        _timeline = new ReadTimeline(clock, _outbox.Add);
        _reader = new ReaderRunner(_timeline, _filter, clock, loggerFactory);
    }

    public override void Dispose()
    {
        _dataLock.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        WarnAboutPlainHttp();

        if (_file.Load() is { } stored)
        {
            Apply(stored, save: false);
        }
        else
        {
            _logger.LogInformation("Sem configuração guardada: esperando a da central em {Central}.", _options.CentralUrl);
        }

        await Task.WhenAll(CollectAsync(stoppingToken), SyncAsync(stoppingToken));
    }

    /// <summary>Solta o leitor, tenta um último envio e guarda em disco o que sobrar.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _reader.StopAsync("o edge foi desligado");
        _timeline.Cut(everything: true);

        if (_lastOutcome == SyncOutcome.Accepted && _outbox.Peek() is { Path: null } page)
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(FarewellLimit);

            try
            {
                if ((await _central.SendAsync(Describe(page), limit.Token)).Outcome == SyncOutcome.Accepted)
                {
                    _outbox.Confirm(page);
                }
            }
            catch (OperationCanceledException)
            {
                // Fica em disco para a próxima partida.
            }
        }

        _outbox.Save();
    }

    private async Task CollectAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_window, _clock, cancellationToken);
                _timeline.Cut();
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }

    private async Task SyncAsync(CancellationToken cancellationToken)
    {
        TimeSpan backoff = TimeSpan.Zero;
        TimeSpan untilNextContact = TimeSpan.Zero;

        try
        {
            while (true)
            {
                long started = _clock.GetTimestamp();

                if (_outbox.Peek() is not { } page)
                {
                    if (untilNextContact > TimeSpan.Zero)
                    {
                        await _outbox.WaitAsync(untilNextContact, cancellationToken);
                        untilNextContact -= _clock.GetElapsedTime(started);
                        continue;
                    }

                    page = new OutboxPage([], null);
                }

                SyncResult result = await _central.SendAsync(Describe(page), cancellationToken);
                LogChange(result);
                untilNextContact = EdgeProtocol.IdleInterval;

                switch (result.Outcome)
                {
                    case SyncOutcome.Accepted:
                        backoff = TimeSpan.Zero;
                        _outbox.Confirm(page);

                        if (result.Reply!.Config is { } config && Apply(config, save: true))
                        {
                            // A central fica sabendo na hora que a configuração já vale.
                            untilNextContact = TimeSpan.Zero;
                        }

                        continue;

                    case SyncOutcome.Refused when page.Batches.Count > 0:
                        _logger.LogError("{Error}. {Count} trechos descartados.", result.Error, page.Batches.Count);
                        _outbox.Discard(page);
                        continue;

                    case SyncOutcome.NotRemote:
                        await _reader.StopAsync("a central passou a cuidar deste leitor");
                        _revision = null;
                        break;
                }

                backoff = Next(backoff);
                await Task.Delay(backoff, _clock, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Encerramento normal.
        }
    }

    private static TimeSpan Next(TimeSpan backoff)
    {
        TimeSpan next = backoff == TimeSpan.Zero ? TimeSpan.FromSeconds(1) : backoff * 2;
        return next < MaxBackoff ? next : MaxBackoff;
    }

    private bool Apply(EdgeConfig config, bool save)
    {
        try
        {
            _filter.Load(config.DefaultAction, config.Rules);
            _window = TimeSpan.FromSeconds(config.Reader.Edge.WindowSeconds);
            _timeline.IgnoredWindow = TimeSpan.FromSeconds(config.Reader.Edge.IgnoredWindowSeconds);
            _outbox.MaxBytes = (long)config.Reader.Edge.BufferMegabytes << 20;
            _reader.Apply(config.ReaderId, config.Reader);
        }
        catch (Exception exception)
        {
            // Pode vir de uma central mais nova. Segue com a anterior e avisa.
            if (_configError != exception.Message)
            {
                _logger.LogError(exception, "Configuração {Revision} não pôde ser aplicada.", config.Revision);
            }

            _configError = exception.Message;
            return false;
        }

        _revision = config.Revision;
        _configError = null;
        _logger.LogInformation("Configuração {Revision} aplicada: leitor {Reader}, antenas {Antennas}, {Rules} regras.",
            config.Revision, config.ReaderId, string.Join(", ", config.Reader.EnabledAntennas), config.Rules.Count);

        if (save)
        {
            _file.Save(config);
        }

        return true;
    }

    private EdgeSync Describe(OutboxPage page)
    {
        (long bytes, DateTimeOffset? since) = _outbox.Stored;

        return new EdgeSync
        {
            Batches = page.Batches,
            Edge = new EdgeReport
            {
                Session = _clock.Session,
                SentAt = _clock.GetUtcNow(),
                Clock = _clock.SystemNow,
                StartedAt = _clock.StartedAt,
                Version = CentralClient.Version,
                Runtime = $"{RuntimeInformation.FrameworkDescription} em {RuntimeInformation.RuntimeIdentifier}",
                Revision = _revision,
                ConfigError = _configError,
                StoredBytes = bytes,
                StoredSince = since,
                RawReads = _timeline.RawReads,
                Records = _timeline.Records,
                LostReads = _outbox.LostReads
            }
        };
    }

    private void LogChange(SyncResult result)
    {
        if (result.Outcome == _lastOutcome)
        {
            return;
        }

        if (result.Outcome == SyncOutcome.Accepted)
        {
            _logger.LogInformation("Em contato com a central em {Central}.", _options.CentralUrl);
        }
        else
        {
            _logger.LogWarning("Sem enviar para a central: {Error}. As leituras ficam guardadas até resolver.", result.Error);
        }

        _lastOutcome = result.Outcome;
    }

    /// <summary>Dois processos na mesma pasta misturariam as leituras de dois leitores.</summary>
    private static FileStream LockData(string data)
    {
        try
        {
            return new FileStream(Path.Combine(data, "em-uso"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException(
                $"Outro rfid-edge já usa a pasta {data}. Para mais de um leitor na mesma máquina, dê um Edge:DataPath a cada um.", exception);
        }
    }

    private void WarnAboutPlainHttp()
    {
        Uri central = new(_options.CentralUrl);

        if (central.Scheme == Uri.UriSchemeHttp && !central.IsLoopback)
        {
            _logger.LogWarning("A conexão com a central não é HTTPS: quem estiver na rede consegue ler a chave e as leituras.");
        }
    }
}

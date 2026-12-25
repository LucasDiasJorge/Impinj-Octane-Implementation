using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rfid.Platform.Edge.Guard;
using Rfid.Platform.Edge.Versions;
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
    private static readonly TimeSpan ReaderStopLimit = TimeSpan.FromSeconds(8);

    /// <summary>De quanto em quanto tempo dizer ao guardião que está tudo andando.</summary>
    private static readonly TimeSpan PulseInterval = TimeSpan.FromSeconds(5);

    /// <summary>Sem uma volta da coleta ou do envio por este tempo, algo travou.</summary>
    private static readonly TimeSpan CollectLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan SyncLimit = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Leitor fora do ar por este tempo: recomeça o programa, que não perde nada com isso e se livra
    /// de uma conexão presa. Se ele nem chegou a conectar, pode ser só um leitor desligado: insiste menos.
    /// </summary>
    private static readonly TimeSpan OfflineLimit = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan NeverOnlineLimit = TimeSpan.FromHours(1);

    /// <summary>Depois disto em modo seguro, tenta de novo com o leitor.</summary>
    private static readonly TimeSpan SafeModeLimit = TimeSpan.FromMinutes(10);

    /// <summary>Quanto esperar um programa anterior, órfão, terminar de soltar os dados.</summary>
    private static readonly TimeSpan LockPatience = TimeSpan.FromSeconds(40);

    private readonly SessionClock _clock;
    private readonly ICentral _central;
    private readonly IGuardLink _guard;
    private readonly ILogger<EdgeWorker> _logger;
    private readonly EdgeOptions _options;
    private readonly Outbox _outbox;
    private readonly ReadTimeline _timeline;
    private readonly ReaderRunner _reader;
    private readonly ConfigManager _config;
    private readonly Updater _updater;
    private readonly IDisposable? _dataLock;

    private string? _replyError;
    private SyncOutcome? _lastOutcome;
    private long _collectedAt;
    private long _syncedAt;
    private volatile bool _contactNow;
    private bool _confirmed;
    private bool _restarting;

    public EdgeWorker(
        SessionClock clock,
        ICentral central,
        IGuardLink guard,
        IOptions<EdgeOptions> options,
        IHostEnvironment environment,
        ILoggerFactory loggerFactory)
    {
        _clock = clock;
        _central = central;
        _guard = guard;
        _options = options.Value;
        _logger = loggerFactory.CreateLogger<EdgeWorker>();

        string data = _options.ResolveDataPath(environment);
        bool safeMode = guard.Briefing.SafeMode;
        LocalFilter filter = new();

        _dataLock = DataLock.Take(data, "em-uso-programa", LockPatience, _logger);
        _outbox = new Outbox(Path.Combine(data, "leituras"), loggerFactory.CreateLogger<Outbox>());
        _timeline = new ReadTimeline(clock, _outbox.Add);
        _reader = new ReaderRunner(_timeline, filter, clock, loggerFactory);
        _config = new ConfigManager(new ConfigFile(data, loggerFactory.CreateLogger<ConfigFile>()), filter, _timeline, _outbox,
            _reader, clock, loggerFactory.CreateLogger<ConfigManager>(), safeMode);
        _updater = new Updater(central, guard, data, _options.FindUpdateBarrier() ?? (OpenSsl.IsMissing ? OpenSsl.Problem : null),
            () => !_config.Status.OnTrial, () => _reader.IsOnline, loggerFactory.CreateLogger<Updater>());
    }

    public override void Dispose()
    {
        _dataLock?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        WarnAboutPlainHttp();
        _collectedAt = _syncedAt = _clock.GetTimestamp();

        if (_guard.Briefing.SafeMode)
        {
            _logger.LogError("Modo seguro: o leitor fica parado, e o edge só fala com a central. Motivo: {Reason}.",
                _guard.Briefing.RestartReason);
            _timeline.SetState(online: false, $"o edge está em modo seguro: {_guard.Briefing.RestartReason}");
        }

        if (!_config.Start())
        {
            _logger.LogInformation("Sem configuração guardada: esperando a da central em {Central}.", _options.CentralUrl);
        }

        try
        {
            Task[] tasks = [CollectAsync(stoppingToken), SyncAsync(stoppingToken), WatchAsync(stoppingToken)];

            // Só o encerramento termina uma delas sem erro; um erro em qualquer uma aparece na hora.
            await await Task.WhenAny(tasks);
            await Task.WhenAll(tasks);
        }
        catch (Exception exception)
        {
            // O guardião conta como queda e religa; o motivo aparece no painel.
            _logger.LogCritical(exception, "Erro inesperado: o programa vai ser religado.");
            _guard.Fail($"erro inesperado: {exception.Message}");
            throw;
        }
    }

    /// <summary>Solta o leitor, tenta um último envio e guarda em disco o que sobrar.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _updater.Stop();
        await base.StopAsync(cancellationToken);

        // Se o SDK estiver preso, as leituras em memória ainda precisam ir para o disco.
        await _reader.StopAsync("o edge foi desligado").WaitAsync(ReaderStopLimit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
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
                await Task.Delay(_config.Window, _clock, cancellationToken);
                Volatile.Write(ref _collectedAt, _clock.GetTimestamp());
                _timeline.Cut();

                if (_config.Check())
                {
                    ContactNow();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }

    /// <summary>Vigia as outras tarefas e o leitor, e dá notícia ao guardião.</summary>
    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                bool collecting = _clock.GetElapsedTime(Volatile.Read(ref _collectedAt)) < CollectLimit;
                bool syncing = _clock.GetElapsedTime(Volatile.Read(ref _syncedAt)) < SyncLimit;

                if (collecting && syncing)
                {
                    _guard.Pulse();
                }
                else
                {
                    _logger.LogError("{Task} não anda. O guardião vai religar o programa.", collecting ? "O envio" : "A coleta");
                }

                if (FindReasonToRestart() is { } reason && !_restarting)
                {
                    _restarting = true;
                    _logger.LogWarning("Recomeçando: {Reason}.", reason);
                    _guard.Restart(reason);
                }

                await Task.Delay(PulseInterval, _clock, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }

    private string? FindReasonToRestart()
    {
        if (_guard.Briefing.SafeMode)
        {
            return _clock.GetUtcNow() - _clock.StartedAt >= SafeModeLimit ? "fim do modo seguro, para tentar de novo com o leitor" : null;
        }

        TimeSpan limit = _reader.WasOnline ? OfflineLimit : NeverOnlineLimit;
        return _reader is { IsRunning: true, IsOnline: false } && _reader.InThisCondition >= limit
            ? $"o leitor ficou {limit.TotalMinutes:F0} min fora do ar"
            : null;
    }

    private void ContactNow()
    {
        _contactNow = true;
        _outbox.Wake();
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
                Volatile.Write(ref _syncedAt, started);

                if (_outbox.Peek() is not { } page)
                {
                    if (untilNextContact > TimeSpan.Zero && !_contactNow)
                    {
                        await _outbox.WaitAsync(untilNextContact, cancellationToken);
                        untilNextContact -= _clock.GetElapsedTime(started);
                        continue;
                    }

                    page = new OutboxPage([], null);
                }

                _contactNow = false;
                SyncResult result = await _central.SendAsync(Describe(page), cancellationToken);
                LogChange(result);
                untilNextContact = EdgeProtocol.IdleInterval;

                switch (result.Outcome)
                {
                    case SyncOutcome.Accepted:
                        backoff = TimeSpan.Zero;
                        _outbox.Confirm(page);

                        Obey(result.Reply!);
                        continue;

                    // Uma versão em teste que a central não entende não pode jogar leituras fora: a anterior as envia.
                    case SyncOutcome.Refused when page.Batches.Count > 0 && !IsVersionOnTrial:
                        _logger.LogError("{Error}. {Count} trechos descartados.", result.Error, page.Batches.Count);
                        _outbox.Discard(page);
                        continue;

                    case SyncOutcome.NotRemote:
                        _updater.Follow(null);
                        _config.Release();
                        await _reader.StopAsync("a central passou a cuidar deste leitor");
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

    private bool IsVersionOnTrial => _guard.Briefing.OnTrial && !_confirmed;

    private void Obey(CentralReply reply)
    {
        _replyError = reply.ConfigError;

        // A central fica sabendo na hora do que mudou.
        if (reply.Config is { } config && _config.Receive(config, reply.RetryConfig))
        {
            ContactNow();

            if (_guard.Briefing.SafeMode && !_restarting)
            {
                _restarting = true;
                _guard.Restart("chegou configuração nova no modo seguro");
            }
        }

        // Quem fala com a central pode ser consertado por ela; quem lia tem que continuar lendo.
        bool reading = _reader.IsOnline && _reader.InThisCondition >= ConfigManager.StableAfter;

        if (IsVersionOnTrial && !_config.Status.OnTrial && (reading || !_guard.Briefing.WasReading))
        {
            _confirmed = true;
            _guard.Confirm();
            ContactNow();
        }

        _updater.Follow(reply.Update);
    }

    private EdgeSync Describe(OutboxPage page)
    {
        (long bytes, DateTimeOffset? since) = _outbox.Stored;
        ConfigStatus config = _config.Status;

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
                Revision = config.Revision,
                ConfigOnTrial = config.OnTrial,
                RejectedRevision = config.Rejected,
                ConfigError = Shorten(_replyError ?? config.Error),
                Health = new EdgeHealth
                {
                    Restarts = _guard.Briefing.Restarts,
                    RestartReason = Shorten(_guard.Briefing.RestartReason),
                    SafeMode = _guard.Briefing.SafeMode,
                    StorageError = Shorten(_outbox.Error ?? _config.StorageError)
                },
                Package = new EdgePackageReport
                {
                    Runtime = EdgePackage.CurrentRuntime,
                    Sha256 = _guard.Briefing.Package,
                    OnTrial = IsVersionOnTrial,
                    Rejected = _updater.Rejected is { } rejected ? rejected with { Reason = Shorten(rejected.Reason)! } : null
                },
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

    private static string? Shorten(string? text)
    {
        return text?.Length > EdgeProtocol.MaxTextLength ? text[..EdgeProtocol.MaxTextLength] : text;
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

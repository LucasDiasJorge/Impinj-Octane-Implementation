using Rfid.Platform.Core;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Pipeline;

/// <summary>
/// Laço principal: esvazia a fila de leituras, avança o relógio do motor, avalia insights
/// e faz a manutenção do banco. Tudo em uma única tarefa, então a ordem dos eventos é estável.
/// </summary>
public sealed class PlatformPipeline : BackgroundService
{
    private const int InsightHistoryDays = 29;

    private static readonly TimeSpan DrainInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AliveInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromHours(1);

    /// <summary>Espera após a virada da hora para os últimos eventos dela já estarem gravados.</summary>
    private static readonly TimeSpan HourSettling = TimeSpan.FromMinutes(1);

    private readonly PlatformEngine _engine;
    private readonly PlatformStore _store;
    private readonly ReadQueue _queue;
    private readonly EdgeGateway _edges;
    private readonly EventLog _events;
    private readonly DeliveryMonitor _delivery;
    private readonly UsageRecorder _usage;
    private readonly LiveOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PlatformPipeline> _logger;

    private ExternalSignals _history = new();
    private DateTimeOffset _nextSweep;
    private DateTimeOffset _nextInsights;
    private DateTimeOffset _nextAlive;
    private DateTimeOffset _nextMaintenance;

    public PlatformPipeline(
        PlatformEngine engine,
        PlatformStore store,
        ReadQueue queue,
        EdgeGateway edges,
        EventLog events,
        DeliveryMonitor delivery,
        UsageRecorder usage,
        LiveOptions options,
        TimeProvider time,
        ILogger<PlatformPipeline> logger)
    {
        _engine = engine;
        _store = store;
        _queue = queue;
        _edges = edges;
        _events = events;
        _delivery = delivery;
        _usage = usage;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>Recupera o estado antes de qualquer leitor começar a reportar.</summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        IReadOnlyList<Core.Presence.RestoredPresence> presences = _store.GetOpenPresences();

        _engine.Restore(presences, _store.GetInsights(), now);
        CloseReaderSessions(now);
        _events.Publish(_engine.LoadRules(_store.GetRules(), now));
        _logger.LogInformation("Estado recuperado: {Count} tags presentes antes do reinício.", presences.Count);

        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(DrainInterval, _time);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    RunOnce(_time.GetUtcNow());
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Falha no ciclo do pipeline; seguindo para o próximo.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        Drain();
        _edges.Close();
        _edges.Confirm(_events.Flush());
        _usage.Flush();
        _store.SaveLastAlive(_time.GetUtcNow());
    }

    /// <summary>
    /// Sem isto, o tempo com a plataforma desligada contaria como leitor disponível nos relatórios.
    /// </summary>
    private void CloseReaderSessions(DateTimeOffset now)
    {
        (IReadOnlyList<string> readers, DateTimeOffset until) = _store.GetReadersLeftOnline();

        _events.Publish(readers.Select(reader => new PlatformEvent
        {
            Type = EventTypes.ReaderOffline,
            OccurredAt = until,
            RecordedAt = now,
            ReaderId = reader,
            Reason = "a plataforma foi desligada"
        }));
        _edges.StartFrom(until);
    }

    private void RunOnce(DateTimeOffset now)
    {
        Drain();
        _edges.Process();

        if (IsDue(ref _nextSweep, SweepInterval, now))
        {
            _edges.CheckContact(now);
            _events.Publish(_engine.Tick(now));
        }

        if (IsDue(ref _nextInsights, TimeSpan.FromSeconds(_options.Current.Insights.EvaluateEverySeconds), now))
        {
            EvaluateInsights(now);
        }

        _edges.Confirm(_events.Flush());

        if (IsDue(ref _nextAlive, AliveInterval, now))
        {
            _usage.Flush();
            _store.SaveLastAlive(now);
        }

        if (IsDue(ref _nextMaintenance, MaintenanceInterval, now))
        {
            Maintain(now);
        }
    }

    private void Drain()
    {
        while (_queue.TryTake(out TagRead? read))
        {
            _events.Publish(_engine.Ingest(read!));
        }
    }

    private void EvaluateInsights(DateTimeOffset now)
    {
        RefreshHistory(now);

        InsightEvaluation evaluation = _engine.EvaluateInsights(_history with { Delivery = _delivery.Status }, now);
        _events.Publish(evaluation.Events);

        foreach (Insight insight in evaluation.ToPersist)
        {
            _store.SaveInsight(insight);
        }
    }

    /// <summary>O histórico só muda quando uma hora se completa.</summary>
    private void RefreshHistory(DateTimeOffset now)
    {
        DateTimeOffset settled = now.ToUniversalTime() - HourSettling;
        DateTimeOffset currentHour = new(settled.Year, settled.Month, settled.Day, settled.Hour, 0, 0, TimeSpan.Zero);
        DateTimeOffset lastFullHour = currentHour.AddHours(-1);

        if (_history.LastFullHour == lastFullHour)
        {
            return;
        }

        _history = new ExternalSignals
        {
            LastFullHour = lastFullHour,
            HourlyEntries = _store.HourlyEntries(currentHour.AddDays(-InsightHistoryDays), currentHour)
        };
    }

    private void Maintain(DateTimeOffset now)
    {
        int pruned = _store.Prune(now.AddDays(-_options.Current.Storage.RetentionDays));
        int dropped = _store.TrimOutbox(_options.Current.Delivery.MaxPending);
        _delivery.RecordDropped(dropped);

        if (pruned > 0)
        {
            _logger.LogInformation("{Count} eventos antigos removidos.", pruned);
        }

        if (dropped > 0)
        {
            _logger.LogWarning("{Count} eventos descartados: a fila de entrega passou do teto.", dropped);
        }
    }

    private static bool IsDue(ref DateTimeOffset next, TimeSpan interval, DateTimeOffset now)
    {
        if (now < next)
        {
            return false;
        }

        next = now + interval;
        return true;
    }
}

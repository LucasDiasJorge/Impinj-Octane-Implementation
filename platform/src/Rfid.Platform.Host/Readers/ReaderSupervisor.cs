using Rfid.Platform.Core;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Readers;

/// <summary>
/// Cuida de cada leitor em separado: a queda de um não afeta os outros, e trocar a configuração só
/// reinicia os que mudaram. Os remotos ficam por conta do edge; aqui eles só são registrados.
/// </summary>
public sealed class ReaderSupervisor : IHostedService
{
    /// <summary>Um leitor remoto não reinicia aqui quando a configuração dele muda.</summary>
    private const string RemoteFingerprint = "edge";

    private readonly LiveOptions _live;
    private readonly PlatformEngine _engine;
    private readonly ReadQueue _queue;
    private readonly EventLog _events;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ReaderSupervisor> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Supervision> _supervised = new(StringComparer.OrdinalIgnoreCase);
    private bool _running;

    public ReaderSupervisor(
        LiveOptions live,
        PlatformEngine engine,
        ReadQueue queue,
        EventLog events,
        TimeProvider time,
        ILoggerFactory loggerFactory)
    {
        _live = live;
        _engine = engine;
        _queue = queue;
        _events = events;
        _time = time;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ReaderSupervisor>();
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, ReaderOptions> readers = _live.Current.Readers;

        if (readers.Count == 0)
        {
            _logger.LogWarning("Nenhum leitor configurado. Adicione um no painel ou, para ver a plataforma sem hardware, use o perfil Demo.");
        }

        lock (_gate)
        {
            _running = true;
        }

        Apply(readers);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] tasks;

        lock (_gate)
        {
            _running = false;

            foreach (Supervision supervision in _supervised.Values)
            {
                supervision.Cancellation.Cancel();
            }

            tasks = _supervised.Values.Select(supervision => supervision.Completion).ToArray();
        }

        await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>
    /// Inicia, reinicia ou encerra leitores até ficarem como pedido. Não espera: cada leitor
    /// segue no próprio ritmo, porque encerrar uma conexão pode levar segundos.
    /// </summary>
    public void Apply(IReadOnlyDictionary<string, ReaderOptions> readers)
    {
        lock (_gate)
        {
            if (!_running)
            {
                return;
            }

            foreach ((string id, Supervision supervision) in _supervised.ToList())
            {
                if (supervision.Fingerprint is not null && !readers.ContainsKey(id))
                {
                    supervision.Cancellation.Cancel();
                    _supervised[id] = new Supervision(null, new CancellationTokenSource(), RemoveAsync(id, supervision.Completion));
                }
            }

            foreach ((string id, ReaderOptions options) in readers)
            {
                bool remote = options.Connection == ReaderConnection.Edge;
                string fingerprint = remote ? RemoteFingerprint : PlatformJson.Serialize(options);
                Supervision? current = _supervised.GetValueOrDefault(id);

                if (current?.Fingerprint == fingerprint)
                {
                    if (remote)
                    {
                        _engine.UpdateReader(id, Describe(options), options.EnabledAntennas);
                    }

                    continue;
                }

                // O leitor aceita uma conexão por vez: a nova só começa quando a anterior terminar.
                current?.Cancellation.Cancel();
                CancellationTokenSource cancellation = new();
                Task completion = RestartAsync(id, options, current?.Completion ?? Task.CompletedTask, cancellation.Token);
                _supervised[id] = new Supervision(fingerprint, cancellation, completion);
            }
        }
    }

    private async Task RemoveAsync(string id, Task previous)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);

        _events.Publish(_engine.RemoveReader(id, _time.GetUtcNow()));
        _logger.LogInformation("Leitor {Reader} removido.", id);
    }

    private async Task RestartAsync(string id, ReaderOptions options, Task previous, CancellationToken cancellationToken)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        Disconnect(id, "configuração do leitor alterada");
        bool remote = options.Connection == ReaderConnection.Edge;
        _engine.RegisterReader(id, Describe(options), _time.GetUtcNow(), options.EnabledAntennas, remote);

        if (!remote)
        {
            await new ReaderLoop(id, options, _time, _loggerFactory).RunAsync(
                () => SetState(id, ReaderState.Online),
                error => SetState(id, ReaderState.Offline, error),
                _queue.Add,
                cancellationToken);
        }
    }

    /// <summary>Fecha o período conectado, se havia um, para o tempo no ar sair certo nos relatórios.</summary>
    private void Disconnect(string id, string reason)
    {
        if (_engine.FindReader(id)?.State == ReaderState.Online)
        {
            SetState(id, ReaderState.Offline, reason);
        }
    }

    private void SetState(string id, ReaderState state, string? error = null)
    {
        _events.Publish(_engine.SetReaderState(id, state, _time.GetUtcNow(), error));
    }

    private static string Describe(ReaderOptions options)
    {
        string source = options.Type == ReaderSourceType.Simulator ? "simulador" : options.Hostname;
        return options.Connection == ReaderConnection.Direct ? source : source.Length == 0 ? "edge" : $"edge, {source}";
    }

    /// <param name="Fingerprint">Configuração em uso; nulo depois que o leitor foi removido.</param>
    private sealed record Supervision(string? Fingerprint, CancellationTokenSource Cancellation, Task Completion);
}

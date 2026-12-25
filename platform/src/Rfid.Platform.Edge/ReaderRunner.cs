using Microsoft.Extensions.Logging;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Edge;

/// <summary>Mantém o leitor rodando com a configuração atual e o reinicia só quando ela muda.</summary>
internal sealed class ReaderRunner
{
    private readonly ReadTimeline _timeline;
    private readonly LocalFilter _filter;
    private readonly SessionClock _clock;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ReaderRunner> _logger;
    private volatile Condition _condition;
    private volatile bool _filterFailed;
    private string? _fingerprint;
    private CancellationTokenSource _cancellation = new();
    private Task _completion = Task.CompletedTask;

    public ReaderRunner(ReadTimeline timeline, LocalFilter filter, SessionClock clock, ILoggerFactory loggerFactory)
    {
        _timeline = timeline;
        _filter = filter;
        _clock = clock;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ReaderRunner>();
        _condition = new Condition(false, clock.GetTimestamp(), null);
    }

    public bool IsRunning => _fingerprint is not null;
    public bool IsOnline => _condition.Online;
    public string? LastError => _condition.Error;

    /// <summary>Se conectou alguma vez desde que o programa ligou.</summary>
    public bool WasOnline { get; private set; }

    /// <summary>Há quanto tempo o leitor está conectado, ou fora do ar.</summary>
    public TimeSpan InThisCondition => _clock.GetElapsedTime(_condition.Since);

    /// <returns>Se o leitor precisou recomeçar.</returns>
    public bool Apply(string readerId, ReaderOptions options)
    {
        // Mudar a janela ou o espaço em disco não mexe com o leitor.
        ReaderOptions hardware = PlatformJson.Deserialize<ReaderOptions>(PlatformJson.Serialize(options));
        hardware.Edge = new EdgeTuning();
        string fingerprint = $"{readerId}\n{PlatformJson.Serialize(hardware)}";

        if (fingerprint == _fingerprint)
        {
            return false;
        }

        bool restarting = _fingerprint is not null;
        _fingerprint = fingerprint;
        _cancellation.Cancel();
        _cancellation = new CancellationTokenSource();
        SetCondition(online: false, _condition.Error);
        _completion = RunAsync(readerId, options, _completion, restarting, _cancellation.Token);
        return true;
    }

    /// <summary>Solta o leitor, para outro programa poder se conectar a ele.</summary>
    public async Task StopAsync(string reason)
    {
        if (_fingerprint is null)
        {
            return;
        }

        _fingerprint = null;
        _cancellation.Cancel();
        await _completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        SetCondition(online: false, reason);
        _timeline.SetState(online: false, reason);
    }

    /// <summary>O leitor aceita uma conexão por vez: a nova só começa quando a anterior terminar.</summary>
    private async Task RunAsync(
        string readerId, ReaderOptions options, Task previous, bool restarting, CancellationToken cancellationToken)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);

        if (restarting)
        {
            _timeline.SetState(online: false, "configuração do leitor alterada");
        }

        await new ReaderLoop(readerId, options, _clock, _loggerFactory).RunAsync(
            () => Report(online: true, null),
            error => Report(online: false, error),
            Receive,
            cancellationToken);

        void Report(bool online, string? error)
        {
            // Uma conexão que terminou de abrir depois da troca é da configuração antiga.
            if (!cancellationToken.IsCancellationRequested)
            {
                SetCondition(online, error);
                _timeline.SetState(online, error);
            }
        }
    }

    private void SetCondition(bool online, string? error)
    {
        long since = _condition.Online == online && !online ? _condition.Since : _clock.GetTimestamp();
        _condition = new Condition(online, since, error);
        WasOnline |= online;
    }

    /// <summary>Roda na linha do SDK, onde uma exceção derrubaria o processo inteiro.</summary>
    private void Receive(TagRead read)
    {
        bool ignored = false;

        try
        {
            ignored = _filter.IsIgnored(read);
        }
        catch (Exception exception)
        {
            // Na dúvida a leitura segue: a central aplica o filtro de novo.
            if (!_filterFailed)
            {
                _filterFailed = true;
                _logger.LogError(exception, "O filtro falhou com o EPC {Epc}. A leitura foi enviada sem filtrar.", read.Epc);
            }
        }

        _timeline.Add(read, ignored);
    }

    private sealed record Condition(bool Online, long Since, string? Error);
}

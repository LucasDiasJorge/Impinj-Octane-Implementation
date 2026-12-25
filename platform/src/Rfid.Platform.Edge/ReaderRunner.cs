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
    private string? _fingerprint;
    private CancellationTokenSource _cancellation = new();
    private Task _completion = Task.CompletedTask;

    public ReaderRunner(ReadTimeline timeline, LocalFilter filter, SessionClock clock, ILoggerFactory loggerFactory)
    {
        _timeline = timeline;
        _filter = filter;
        _clock = clock;
        _loggerFactory = loggerFactory;
    }

    public void Apply(string readerId, ReaderOptions options)
    {
        // Mudar a janela ou o espaço em disco não mexe com o leitor.
        ReaderOptions hardware = PlatformJson.Deserialize<ReaderOptions>(PlatformJson.Serialize(options));
        hardware.Edge = new EdgeTuning();
        string fingerprint = $"{readerId}\n{PlatformJson.Serialize(hardware)}";

        if (fingerprint == _fingerprint)
        {
            return;
        }

        bool restarting = _fingerprint is not null;
        _fingerprint = fingerprint;
        _cancellation.Cancel();
        _cancellation = new CancellationTokenSource();
        _completion = RunAsync(readerId, options, _completion, restarting, _cancellation.Token);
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
            () => _timeline.SetState(online: true),
            error => _timeline.SetState(online: false, error),
            Receive,
            cancellationToken);
    }

    private void Receive(TagRead read)
    {
        _timeline.Add(read, _filter.IsIgnored(read));
    }
}

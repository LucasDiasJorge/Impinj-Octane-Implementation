using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rfid.Platform.Core;

namespace Rfid.Platform.Edge.Guard;

/// <param name="Silence">Sem pulso por este tempo, o programa travou.</param>
/// <param name="Trial">Prazo para uma versão nova se firmar.</param>
/// <param name="Stop">Quanto esperar um encerramento limpo antes de matar.</param>
internal sealed record GuardianLimits(TimeSpan Silence, TimeSpan Trial, TimeSpan Stop)
{
    public static readonly GuardianLimits Default = new(
        Silence: TimeSpan.FromMinutes(1), Trial: TimeSpan.FromMinutes(5), Stop: TimeSpan.FromSeconds(20));
}

/// <summary>
/// Mantém o edge de pé. É um processo à parte, pequeno de propósito: não fala com o leitor nem com a
/// rede, e é o único pedaço que a atualização à distância não troca. O que quebrar no resto, ele religa.
/// </summary>
internal sealed class Guardian : BackgroundService
{
    private readonly IWorkerLauncher _launcher;
    private readonly RecoveryPlan _plan;
    private readonly Versions.VersionStore _versions;
    private readonly GuardianLimits _limits;
    private readonly string _home;
    private readonly ILogger<Guardian> _logger;

    public Guardian(
        IWorkerLauncher launcher, RecoveryPlan plan, Versions.VersionStore versions, GuardianLimits limits,
        IHostEnvironment environment, ILogger<Guardian> logger)
    {
        _launcher = launcher;
        _plan = plan;
        _versions = versions;
        _limits = limits;
        _home = environment.ContentRootPath;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Launch launch = _plan.Next();
                await Task.Delay(launch.Delay, stoppingToken);

                long started = TimeProvider.System.GetTimestamp();

                if (await RunAsync(launch, stoppingToken) is { } ending)
                {
                    _plan.Record(launch, ending, TimeProvider.System.GetElapsedTime(started));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Se o guardião parar, ninguém mais religa nada.
                _logger.LogError(exception, "Erro inesperado no guardião. Tentando de novo.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <returns>Como terminou; nulo se foi o guardião que mandou encerrar tudo.</returns>
    private async Task<Ending?> RunAsync(Launch launch, CancellationToken stop)
    {
        Briefing briefing = new()
        {
            Home = _home,
            Package = launch.Package?.Sha256,
            OnTrial = launch.OnTrial,
            WasReading = launch.WasReading,
            SafeMode = launch.SafeMode,
            Restarts = _plan.Restarts,
            RestartReason = _plan.RestartReason,
            Rejected = _versions.State.Rejected
        };

        IWorker worker;

        try
        {
            worker = _launcher.Start(launch, briefing);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return new Ending(EndingKind.Failed, $"o programa não abriu: {WorkerLauncher.Explain(exception)}");
        }

        await using (worker)
        {
            Ending? ending = await WatchAsync(worker, launch.OnTrial, stop);
            int code = await worker.StopAsync(_limits.Stop);

            // Sem motivo melhor, o código de saída é o que há para contar.
            return stop.IsCancellationRequested ? null : ending ?? new Ending(EndingKind.Failed, DescribeExit(code));
        }
    }

    /// <returns>Por que parar o programa; nulo se ele encerrou sozinho ou se o guardião vai encerrar.</returns>
    private async Task<Ending?> WatchAsync(IWorker worker, bool onTrial, CancellationToken stop)
    {
        long started = TimeProvider.System.GetTimestamp();
        long lastPulse = started;

        while (true)
        {
            TimeSpan silenceLeft = _limits.Silence - TimeProvider.System.GetElapsedTime(lastPulse);
            TimeSpan trialLeft = _limits.Trial - TimeProvider.System.GetElapsedTime(started);

            // Decidido antes de esperar: o temporizador pode disparar um instante antes do prazo medido.
            bool trialEndsFirst = onTrial && trialLeft < silenceLeft;
            TimeSpan patience = trialEndsFirst ? trialLeft : silenceLeft;

            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(patience > TimeSpan.Zero ? patience : TimeSpan.Zero);
            string? line;

            try
            {
                line = await worker.ReadAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                return stop.IsCancellationRequested ? null
                    : trialEndsFirst
                        ? new Ending(EndingKind.TrialExpired, "não conseguiu ler e falar com a central no prazo")
                        : new Ending(EndingKind.Failed, "o programa travou");
            }

            if (line is null)
            {
                return null;
            }

            if (!line.StartsWith(GuardMessages.Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line[GuardMessages.Prefix.Length..].Split(' ', 2);

            switch (parts[0])
            {
                case GuardMessages.Pulse:
                    lastPulse = TimeProvider.System.GetTimestamp();
                    break;

                case GuardMessages.Confirm when onTrial:
                    onTrial = false;
                    _plan.Confirm();
                    break;

                case GuardMessages.Install when parts.Length == 2 && ReadRequest(parts[1]) is { } request:
                    _plan.Install(request);
                    return new Ending(EndingKind.Replaced, $"versão {request.Package.Version}");

                case GuardMessages.Restart:
                    return new Ending(EndingKind.Asked, parts.ElementAtOrDefault(1) ?? "o programa pediu");

                case GuardMessages.Fail:
                    return new Ending(EndingKind.Failed, parts.ElementAtOrDefault(1) ?? "erro inesperado");
            }
        }
    }

    private InstallRequest? ReadRequest(string json)
    {
        try
        {
            return PlatformJson.Deserialize<InstallRequest>(json);
        }
        catch (JsonException exception)
        {
            _logger.LogError(exception, "Pedido de troca de versão ilegível.");
            return null;
        }
    }

    private static string DescribeExit(int code)
    {
        const int SignalBase = 128;
        const int KillSignal = 9;

        return code switch
        {
            0 => "o programa encerrou sozinho",
            SignalBase + KillSignal => "o sistema matou o programa, em geral por falta de memória",
            > SignalBase and < 2 * SignalBase => $"o programa caiu (sinal {code - SignalBase})",
            _ => $"o programa caiu (código {code})"
        };
    }
}

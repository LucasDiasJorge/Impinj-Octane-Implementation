using Microsoft.Extensions.Logging;
using Rfid.Platform.Edge.Versions;

namespace Rfid.Platform.Edge.Guard;

/// <param name="Package">Versão a ligar; nulo liga o programa instalado.</param>
internal sealed record Launch(InstalledPackage? Package, bool OnTrial, bool WasReading, bool SafeMode, TimeSpan Delay);

internal enum EndingKind
{
    /// <summary>Caiu, travou ou nem abriu.</summary>
    Failed,

    /// <summary>A versão em teste não se firmou no prazo.</summary>
    TrialExpired,

    /// <summary>O próprio programa pediu para começar do zero.</summary>
    Asked,

    /// <summary>Parou para dar lugar a uma versão nova.</summary>
    Replaced
}

internal sealed record Ending(EndingKind Kind, string Reason);

/// <summary>
/// Decide o que ligar depois de cada parada. Nunca desiste, e a cada degrau arrisca menos: religa,
/// volta da versão em teste, liga sem mexer no leitor e, por fim, volta à versão anterior.
/// </summary>
internal sealed class RecoveryPlan
{
    public const int MaxTrialLaunches = 3;
    public const int FailuresBeforeSafeMode = 5;
    public const int SafeFailuresBeforeFallback = 3;

    /// <summary>Quem ficou de pé por este tempo não está caindo em sequência.</summary>
    public static readonly TimeSpan HealthyAfter = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(1);

    private readonly VersionStore _versions;
    private readonly ILogger<RecoveryPlan> _logger;
    private int _failures;
    private int _safeFailures;
    private bool _safeMode;

    public RecoveryPlan(VersionStore versions, ILogger<RecoveryPlan> logger)
    {
        _versions = versions;
        _logger = logger;
    }

    public int Restarts { get; private set; }
    public string? RestartReason { get; private set; }

    public Launch Next()
    {
        if (_versions.State.Trial is { Launches: >= MaxTrialLaunches })
        {
            Reject(RestartReason ?? "o aparelho reiniciou várias vezes com ela em teste");
        }

        _versions.CleanUp();

        if (_versions.State.Trial is { } trial)
        {
            _versions.CountTrialLaunch();
            return new Launch(trial.Package, OnTrial: true, trial.WasReading, SafeMode: false, NextDelay());
        }

        return new Launch(_versions.State.Active, OnTrial: false, WasReading: false, _safeMode, NextDelay());
    }

    public void Confirm()
    {
        _logger.LogInformation("Versão {Version} funcionando: passa a valer.", _versions.State.Trial?.Package.Version);
        _versions.ConfirmTrial();
        _failures = 0;
    }

    public void Install(InstallRequest request)
    {
        _logger.LogInformation("Trocando para a versão {Version}, em teste.", request.Package.Version);
        _versions.BeginTrial(request.Package, request.WasReading);
    }

    public void Record(Launch launch, Ending ending, TimeSpan uptime)
    {
        if (ending.Kind == EndingKind.Replaced)
        {
            Reset();
            return;
        }

        Restarts++;
        RestartReason = ending.Reason;

        if (ending.Kind == EndingKind.Asked)
        {
            Reset();
            return;
        }

        _logger.LogError("O programa parou: {Reason}.", ending.Reason);
        _failures = uptime >= HealthyAfter ? 1 : _failures + 1;

        // Confirmada no meio do caminho, a versão já não está em teste.
        if (_versions.State.Trial is not null)
        {
            if (ending.Kind == EndingKind.TrialExpired)
            {
                Reject(ending.Reason);
            }
        }
        else if (launch.SafeMode)
        {
            _safeFailures++;

            if (_safeFailures >= SafeFailuresBeforeFallback && _versions.State.Active is { } active)
            {
                _logger.LogError("A versão {Version} não fica de pé nem em modo seguro: voltando à anterior.", active.Version);
                _versions.FallBack(ending.Reason);
                Reset();
            }
        }
        else if (_failures >= FailuresBeforeSafeMode)
        {
            _logger.LogError("Caiu {Count} vezes seguidas: ligando em modo seguro, sem mexer no leitor.", _failures);
            Reset();
            _safeMode = true;
        }
    }

    private void Reject(string reason)
    {
        _logger.LogError("Versão {Version} descartada: {Reason}. Voltando à anterior.", _versions.State.Trial?.Package.Version, reason);
        _versions.RejectTrial(reason);
        _failures = 0;
    }

    private void Reset()
    {
        _failures = 0;
        _safeFailures = 0;
        _safeMode = false;
    }

    private TimeSpan NextDelay()
    {
        if (_failures == 0)
        {
            return TimeSpan.Zero;
        }

        double seconds = Math.Pow(2, Math.Min(_failures - 1, 10));
        return seconds < MaxDelay.TotalSeconds ? TimeSpan.FromSeconds(seconds) : MaxDelay;
    }
}

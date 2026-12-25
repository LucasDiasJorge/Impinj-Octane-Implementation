using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rfid.Platform.Core;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge.Versions;

/// <summary>Uma versão recebida da central e já aberta no disco.</summary>
internal sealed record InstalledPackage(string Sha256, string Version, long Attempt);

/// <param name="Launches">Quantas vezes já foi ligada sem se firmar. Fica no disco para valer até se o aparelho reiniciar.</param>
/// <param name="WasReading">O leitor lia antes da troca, então a versão nova também tem que ler.</param>
internal sealed record PackageTrial(InstalledPackage Package, bool WasReading, int Launches = 0);

/// <summary>Nulo em <see cref="Active"/> quer dizer o programa instalado à mão, que nunca é apagado nem trocado.</summary>
internal sealed record VersionState
{
    public InstalledPackage? Active { get; init; }
    public InstalledPackage? Previous { get; init; }
    public PackageTrial? Trial { get; init; }
    public RejectedPackage? Rejected { get; init; }
}

/// <summary>
/// Quais versões estão no aparelho e qual vale. Só o guardião grava, então não há dois donos.
/// </summary>
internal sealed class VersionStore
{
    private const int FolderNameLength = 16;

    private readonly string _directory;
    private readonly ILogger<VersionStore> _logger;

    public VersionStore(string directory, ILogger<VersionStore> logger)
    {
        _directory = directory;
        _logger = logger;
        State = Load();
    }

    private string StatePath => Path.Combine(_directory, "estado.json");

    public VersionState State { get; private set; }

    public static string FolderOf(string directory, string sha256)
    {
        return Path.Combine(directory, sha256[..FolderNameLength]);
    }

    public string ProgramOf(InstalledPackage package)
    {
        return Path.Combine(FolderOf(_directory, package.Sha256), EdgePackage.ProgramName(EdgePackage.CurrentRuntime));
    }

    /// <summary>Uma versão chegou: fica em teste até se firmar.</summary>
    public void BeginTrial(InstalledPackage package, bool wasReading)
    {
        Change(State with { Trial = new PackageTrial(package, wasReading), Rejected = null });
    }

    public void CountTrialLaunch()
    {
        Change(State with { Trial = State.Trial! with { Launches = State.Trial.Launches + 1 } });
    }

    public void ConfirmTrial()
    {
        if (State.Trial is { } trial)
        {
            Change(State with { Active = trial.Package, Previous = State.Active, Trial = null });
        }
    }

    public void RejectTrial(string reason)
    {
        if (State.Trial is { } trial)
        {
            Change(State with { Trial = null, Rejected = Reject(trial.Package, reason) });
        }
    }

    /// <summary>A versão em uso, que já tinha se firmado, deixou de funcionar.</summary>
    public void FallBack(string reason)
    {
        if (State.Active is { } active)
        {
            Change(State with { Active = State.Previous, Previous = null, Rejected = Reject(active, reason) });
        }
    }

    /// <summary>Apaga as versões que não servem mais. Só com o programa parado, que pode estar abrindo uma nova.</summary>
    public void CleanUp()
    {
        HashSet<string> kept = new[] { State.Active, State.Previous, State.Trial?.Package }
            .OfType<InstalledPackage>()
            .Select(package => FolderOf(_directory, package.Sha256))
            .ToHashSet(StringComparer.Ordinal);

        try
        {
            if (!Directory.Exists(_directory))
            {
                return;
            }

            foreach (string unused in Directory.EnumerateDirectories(_directory).Where(path => !kept.Contains(path)).ToList())
            {
                Directory.Delete(unused, recursive: true);
            }

            foreach (string leftover in Directory.EnumerateFiles(_directory).Where(path => path != StatePath).ToList())
            {
                File.Delete(leftover);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Não foi possível apagar versões antigas em {Path}.", _directory);
        }
    }

    private static RejectedPackage Reject(InstalledPackage package, string reason)
    {
        return new RejectedPackage(package.Sha256, package.Attempt, reason);
    }

    private void Change(VersionState state)
    {
        State = state;

        try
        {
            SafeFile.CreateDirectory(_directory);
            SafeFile.Write(StatePath, PlatformJson.Serialize(state));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "Não foi possível gravar qual versão está em uso. Vale até o próximo reinício do aparelho.");
        }
    }

    /// <summary>Sem o arquivo, ou com ele ilegível, vale o programa instalado, que sempre está lá.</summary>
    private VersionState Load()
    {
        try
        {
            return File.Exists(StatePath) ? PlatformJson.Deserialize<VersionState>(File.ReadAllText(StatePath)) : new VersionState();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "{Path} está ilegível; voltando ao programa instalado.", StatePath);
            return new VersionState();
        }
    }
}

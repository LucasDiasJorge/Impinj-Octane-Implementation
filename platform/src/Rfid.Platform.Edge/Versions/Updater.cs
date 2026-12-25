using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rfid.Platform.Core;
using Rfid.Platform.Edge.Guard;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge.Versions;

/// <summary>Versão que estava sendo baixada e conferida; <paramref name="Starts"/> conta quantas vezes já começou.</summary>
internal sealed record PreparationNote(string Sha256, long Attempt, int Starts);

/// <summary>
/// Baixa a versão que a central oferece, confere e só então pede a troca. Tudo acontece com o leitor
/// lendo: se algo der errado até aqui, ninguém percebe. Uma anotação em disco impede que um pedido que
/// derrube o programa seja repetido a cada partida.
/// </summary>
internal sealed class Updater
{
    private const long SpareBytes = 16L << 20;
    private const int MaxDownloads = 5;

    /// <summary>Uma interrupção pode ser falta de energia; duas são o próprio pedido.</summary>
    private const int MaxStarts = 2;

    private static readonly TimeSpan CheckLimit = TimeSpan.FromMinutes(1);

    private readonly ICentral _central;
    private readonly IGuardLink _guard;
    private readonly string _data;
    private readonly string _directory;
    private readonly string _notePath;
    private readonly string? _barrier;
    private readonly Func<bool> _isSettled;
    private readonly Func<bool> _isReading;
    private readonly ILogger<Updater> _logger;
    private readonly Lock _gate = new();
    private PreparationNote? _interrupted;
    private RejectedPackage? _rejected;
    private EdgeUpdateOffer? _working;
    private CancellationTokenSource _cancellation = new();
    private Task _preparing = Task.CompletedTask;

    /// <param name="data">Pasta de dados do edge.</param>
    /// <param name="barrier">Por que este edge não aceita versões; nulo se aceita.</param>
    /// <param name="isSettled">Se não há configuração em teste: uma novidade de cada vez.</param>
    /// <param name="isReading">Se o leitor está conectado.</param>
    public Updater(
        ICentral central, IGuardLink guard, string data, string? barrier, Func<bool> isSettled, Func<bool> isReading,
        ILogger<Updater> logger)
    {
        _central = central;
        _guard = guard;
        _data = data;
        _directory = Path.Combine(data, EdgeOptions.VersionsFolder);
        _notePath = Path.Combine(data, "versao-em-preparo.json");
        _barrier = barrier;
        _isSettled = isSettled;
        _isReading = isReading;
        _logger = logger;
        _interrupted = LoadNote();
        _rejected = _interrupted is { Starts: >= MaxStarts } note
            ? new RejectedPackage(note.Sha256, note.Attempt, "o edge parou duas vezes enquanto a preparava")
            : guard.Briefing.Rejected;
    }

    /// <summary>Espera entre um download que falhou e o próximo.</summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

    public RejectedPackage? Rejected
    {
        get
        {
            lock (_gate)
            {
                return _rejected;
            }
        }
    }

    /// <summary>Recebe a cada contato o que a central quer. Deixou de querer, o download para.</summary>
    public void Follow(EdgeUpdateOffer? offer)
    {
        lock (_gate)
        {
            if (offer == _working)
            {
                return;
            }

            if (_working is not null)
            {
                _cancellation.Cancel();
                _working = null;
                ForgetNote();
            }

            if (offer is null || offer.Sha256 == _guard.Briefing.Package
                || (_rejected?.Sha256 == offer.Sha256 && _rejected.Attempt >= offer.Attempt))
            {
                return;
            }

            if (_barrier is not null)
            {
                _rejected = new RejectedPackage(offer.Sha256, offer.Attempt, _barrier);
                return;
            }

            try
            {
                int starts = _interrupted?.Sha256 == offer.Sha256 && _interrupted.Attempt == offer.Attempt ? _interrupted.Starts : 0;
                SafeFile.Write(_notePath, PlatformJson.Serialize(new PreparationNote(offer.Sha256, offer.Attempt, starts + 1)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _rejected = new RejectedPackage(offer.Sha256, offer.Attempt, $"o disco do aparelho não grava: {exception.Message}");
                return;
            }

            _working = offer;
            _cancellation = new CancellationTokenSource();
            _preparing = PrepareAfterAsync(_preparing, offer, _cancellation.Token);
        }
    }

    public void Stop()
    {
        Follow(null);
    }

    /// <summary>A preparação cancelada ainda está arrumando a pasta; a nova usa os mesmos arquivos.</summary>
    private async Task PrepareAfterAsync(Task previous, EdgeUpdateOffer offer, CancellationToken cancellationToken)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await PrepareAsync(offer, cancellationToken);
    }

    private async Task PrepareAsync(EdgeUpdateOffer offer, CancellationToken cancellationToken)
    {
        string folder = VersionStore.FolderOf(_directory, offer.Sha256);
        bool delivered = false;

        try
        {
            _logger.LogInformation("Baixando a versão {Version}.", offer.Version);
            await FetchAsync(offer, folder, cancellationToken);
            await CheckAsync(folder, cancellationToken);

            while (!_isSettled())
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }

            Finish(offer);
            delivered = true;
            _guard.Install(new InstalledPackage(offer.Sha256, offer.Version, offer.Attempt), _isReading());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A central mudou de ideia, ou o edge está encerrando.
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "A versão {Version} não foi instalada. A atual continua.", offer.Version);
            Finish(offer, exception.Message);
        }
        finally
        {
            if (!delivered)
            {
                TryDeleteFolder(folder);
            }
        }
    }

    /// <summary>São dezenas de MB em um disco pequeno. Se não der agora, o guardião apaga na próxima partida.</summary>
    private void TryDeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Não foi possível apagar {Path}.", folder);
        }
    }

    private void Finish(EdgeUpdateOffer offer, string? problem = null)
    {
        lock (_gate)
        {
            // Se a central já quer outra coisa, a anotação no disco é da outra.
            if (_working != offer)
            {
                return;
            }

            ForgetNote();
            _rejected = problem is null ? _rejected : new RejectedPackage(offer.Sha256, offer.Attempt, problem);
        }
    }

    private void ForgetNote()
    {
        _interrupted = null;
        SafeFile.TryDelete(_notePath);
    }

    private PreparationNote? LoadNote()
    {
        try
        {
            return File.Exists(_notePath) ? PlatformJson.Deserialize<PreparationNote>(File.ReadAllText(_notePath)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(exception, "{Path} está ilegível; seguindo sem ele.", _notePath);
            return null;
        }
    }

    /// <summary>Baixa e abre em uma pasta temporária, que só ganha o nome definitivo depois de completa.</summary>
    private async Task FetchAsync(EdgeUpdateOffer offer, string final, CancellationToken cancellationToken)
    {
        SafeFile.CreateDirectory(_directory);
        string package = $"{final}.zip";
        string temporary = $"{final}.tmp";

        if (Directory.Exists(final))
        {
            Directory.Delete(final, recursive: true);
        }

        RequireSpace(offer);

        try
        {
            await DownloadAsync(offer, package, cancellationToken);
            Unpack(offer, package, temporary);
            Directory.Move(temporary, final);
        }
        finally
        {
            SafeFile.TryDelete(package);

            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
    }

    private void RequireSpace(EdgeUpdateOffer offer)
    {
        long needed = offer.Bytes + offer.UnpackedBytes + SpareBytes;
        long free = new DriveInfo(Path.GetFullPath(_directory)).AvailableFreeSpace;

        if (free < needed)
        {
            throw new IOException($"falta espaço no aparelho: a versão precisa de {needed >> 20} MB e há {free >> 20} MB livres");
        }
    }

    private async Task DownloadAsync(EdgeUpdateOffer offer, string path, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await using FileStream file = new(path, FileMode.Create, FileAccess.ReadWrite);
                await _central.DownloadAsync(offer.Sha256, file, cancellationToken);
                file.Position = 0;

                if (await EdgePackage.HashAsync(file, cancellationToken) != offer.Sha256)
                {
                    throw new HttpRequestException("o pacote chegou diferente do que a central tem");
                }

                return;
            }
            catch (Exception exception) when (exception is HttpRequestException or HttpIOException && attempt < MaxDownloads)
            {
                _logger.LogWarning("O download da versão {Version} falhou: {Error}. Nova tentativa em {Delay} s.",
                    offer.Version, exception.Message, RetryDelay.TotalSeconds);
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }

    private static void Unpack(EdgeUpdateOffer offer, string package, string folder)
    {
        using FileStream file = File.OpenRead(package);
        (EdgeManifest manifest, _) = EdgePackage.Inspect(file);

        if (manifest.Runtime != EdgePackage.CurrentRuntime)
        {
            throw new InvalidDataException($"o pacote é para {manifest.Runtime}, e este aparelho é {EdgePackage.CurrentRuntime}");
        }

        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        file.Position = 0;
        ZipFile.ExtractToDirectory(file, folder);

        // Sem isto, uma queda de energia logo depois da troca encontraria arquivos vazios.
        foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            using FileStream written = new(path, FileMode.Open, FileAccess.ReadWrite);
            written.Flush(flushToDisk: true);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(folder, EdgePackage.ProgramName(manifest.Runtime)),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// Liga a versão nova só para ela dizer que abre neste aparelho. Pega o pacote do processador
    /// errado e o sistema antigo demais sem parar a leitura.
    /// </summary>
    private async Task CheckAsync(string folder, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = WorkerLauncher.Describe(
            Path.Combine(folder, EdgePackage.ProgramName(EdgePackage.CurrentRuntime)), []);
        start.RedirectStandardError = true;
        start.RedirectStandardOutput = true;
        start.Environment.Remove(Briefing.Variable);
        start.Environment[SelfCheck.Variable] = Path.GetFullPath(_data);

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckLimit);

        try
        {
            using Process process = Process.Start(start) ?? throw new Win32Exception("o sistema não criou o processo");

            try
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync(limit.Token);
                string errors = await process.StandardError.ReadToEndAsync(limit.Token);
                await output;
                await process.WaitForExitAsync(limit.Token);

                if (process.ExitCode != 0)
                {
                    string reason = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .LastOrDefault() ?? $"código {process.ExitCode}";
                    throw new InvalidDataException($"a versão não abre neste aparelho: {reason}");
                }
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
        catch (Win32Exception exception)
        {
            throw new InvalidDataException($"a versão não abre neste aparelho: {WorkerLauncher.Explain(exception)}", exception);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidDataException("a versão não respondeu à conferência");
        }
    }
}

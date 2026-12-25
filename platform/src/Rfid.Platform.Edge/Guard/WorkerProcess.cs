using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Rfid.Platform.Core;
using Rfid.Platform.Edge.Versions;

namespace Rfid.Platform.Edge.Guard;

/// <summary>O programa ligado, visto pelo guardião.</summary>
internal interface IWorker : IAsyncDisposable
{
    /// <summary>Próxima linha do programa; nulo quando ele encerrou.</summary>
    ValueTask<string?> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Pede para parar e, se não parar no prazo, encerra à força.</summary>
    /// <returns>Código de saída.</returns>
    Task<int> StopAsync(TimeSpan limit);
}

internal interface IWorkerLauncher
{
    IWorker Start(Launch launch, Briefing briefing);
}

/// <summary>Liga o próprio executável, ou o de uma versão recebida, como processo filho.</summary>
internal sealed class WorkerLauncher(VersionStore versions, string[] arguments) : IWorkerLauncher
{
    public IWorker Start(Launch launch, Briefing briefing)
    {
        ProcessStartInfo start = Describe(launch.Package is { } package ? versions.ProgramOf(package) : null, arguments);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.Environment[Briefing.Variable] = PlatformJson.Serialize(briefing);

        return new WorkerProcess(Process.Start(start) ?? throw new Win32Exception("o sistema não criou o processo"));
    }

    /// <summary>A mensagem do .NET traz os caminhos inteiros; o que importa é o que o sistema respondeu.</summary>
    public static string Explain(Exception exception)
    {
        return exception is Win32Exception { NativeErrorCode: not 0 } refusal
            ? new Win32Exception(refusal.NativeErrorCode).Message
            : exception.Message;
    }

    /// <param name="program">Nulo para o executável deste processo.</param>
    public static ProcessStartInfo Describe(string? program, IEnumerable<string> arguments)
    {
        ProcessStartInfo start = new(program ?? Environment.ProcessPath!) { UseShellExecute = false };

        // Rodando por "dotnet rfid-edge.dll", o executável é o dotnet e falta dizer qual programa.
        if (program is null && Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.dll"));
        }

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}

internal sealed class WorkerProcess(Process process) : IWorker
{
    /// <summary>Depois de fechar a saída, o processo deveria sumir logo.</summary>
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(10);

    public ValueTask<string?> ReadAsync(CancellationToken cancellationToken)
    {
        return process.StandardOutput.ReadLineAsync(cancellationToken);
    }

    public async Task<int> StopAsync(TimeSpan limit)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Já tinha encerrado.
        }

        if (!await WaitAsync(limit))
        {
            Kill();
            await WaitAsync(ExitLimit);
        }

        return process.HasExited ? process.ExitCode : -1;
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            Kill();
            await WaitAsync(ExitLimit);
        }

        process.Dispose();
    }

    private void Kill()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Encerrou neste meio-tempo.
        }
    }

    private async Task<bool> WaitAsync(TimeSpan limit)
    {
        using CancellationTokenSource timeout = new(limit);

        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}

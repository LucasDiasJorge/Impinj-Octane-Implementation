using System.Text;
using Rfid.Platform.Core;
using Rfid.Platform.Edge.Versions;

namespace Rfid.Platform.Edge.Guard;

/// <summary>
/// Lado do programa: fala pela saída padrão e escuta a entrada. Quando a entrada fecha, o guardião
/// pediu para parar ou deixou de existir, e nos dois casos é hora de encerrar.
/// </summary>
internal sealed class GuardLink : IGuardLink
{
    private readonly Stream _output = Console.OpenStandardOutput();
    private readonly Lock _gate = new();

    private GuardLink(Briefing briefing)
    {
        Briefing = briefing;
    }

    public Briefing Briefing { get; }

    /// <summary>Nulo se quem ligou este processo não foi o guardião.</summary>
    public static GuardLink? TryOpen()
    {
        if (Environment.GetEnvironmentVariable(Briefing.Variable) is not { Length: > 0 } json)
        {
            return null;
        }

        // A saída padrão é só da conversa; o que alguma biblioteca imprimir vai para o log.
        Console.SetOut(Console.Error);
        return new GuardLink(PlatformJson.Deserialize<Briefing>(json));
    }

    public void ListenForStop(Action onStop)
    {
        Thread thread = new(() =>
        {
            using Stream input = Console.OpenStandardInput();
            byte[] buffer = new byte[64];

            try
            {
                while (input.Read(buffer) > 0)
                {
                    // O guardião não manda nada; só o fechamento importa.
                }
            }
            catch (IOException)
            {
                // Fechou de mau jeito, mas fechou.
            }

            onStop();
        })
        { IsBackground = true, Name = "guardiao" };

        thread.Start();
    }

    public void Pulse()
    {
        Send(GuardMessages.Pulse);
    }

    public void Confirm()
    {
        Send(GuardMessages.Confirm);
    }

    public void Install(InstalledPackage package, bool wasReading)
    {
        Send(GuardMessages.Install, PlatformJson.Serialize(new InstallRequest(package, wasReading)));
    }

    public void Restart(string reason)
    {
        Send(GuardMessages.Restart, reason);
    }

    public void Fail(string reason)
    {
        Send(GuardMessages.Fail, reason);
    }

    private void Send(string message, string? argument = null)
    {
        string line = $"{GuardMessages.Prefix}{message}{(argument is null ? "" : " " + argument.ReplaceLineEndings(" "))}\n";

        lock (_gate)
        {
            try
            {
                _output.Write(Encoding.UTF8.GetBytes(line));
                _output.Flush();
            }
            catch (IOException)
            {
                // O guardião se foi; o fechamento da entrada encerra este processo.
            }
        }
    }
}

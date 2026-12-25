using System.Net.Sockets;

namespace Rfid.Platform.Host.Readers;

public sealed record ProbeResult(bool Ok, string Message, long Milliseconds);

/// <summary>
/// Confere se há um leitor escutando no endereço. Só abre e fecha a porta LLRP, sem iniciar
/// uma sessão: não derruba quem já estiver conectado nem muda a configuração do leitor.
/// </summary>
public static class ReaderProbe
{
    private const int LlrpPort = 5084;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);

    public static async Task<ProbeResult> TestAsync(string hostname, TimeProvider time, CancellationToken cancellationToken)
    {
        long started = time.GetTimestamp();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Limit);

        try
        {
            using TcpClient client = new();
            await client.ConnectAsync(hostname, LlrpPort, timeout.Token);
            return Result(true, "O leitor respondeu na porta 5084.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result(false, $"Ninguém respondeu em {Limit.TotalSeconds:F0} s. Confira o endereço e se o leitor está ligado na mesma rede.");
        }
        catch (SocketException exception)
        {
            return Result(false, exception.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData => "Nome não encontrado na rede. Tente o endereço IP.",
                SocketError.ConnectionRefused => "O equipamento respondeu, mas não aceita LLRP. Confira se é mesmo o leitor.",
                _ => $"Não foi possível conectar: {exception.Message}"
            });
        }

        ProbeResult Result(bool ok, string message)
        {
            return new ProbeResult(ok, message, (long)time.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}

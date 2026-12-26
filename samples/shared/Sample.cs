using System.Net.Sockets;
using Impinj.OctaneSdk;

namespace Impinj.Samples;

/// <summary>
/// O que todo sample tem em volta: lê a linha de comando e troca a pilha de erro por uma mensagem curta.
/// </summary>
public static class Sample
{
    /// <param name="usage">O que vem depois de <c>dotnet run --</c>. Só valem as opções citadas aqui.</param>
    public static int Run(string[] args, string usage, Action<SampleArgs> body)
    {
        try
        {
            body(new SampleArgs(args, usage));
            return 0;
        }
        catch (SampleUsageException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine($"Uso: dotnet run -- {usage}");
            return 2;
        }
        catch (SocketException) when (!Socket.OSSupportsIPv6)
        {
            // O SDK abre um soquete IPv6 até para endereços IPv4.
            Console.Error.WriteLine("O IPv6 está desligado nesta máquina, e o SDK da Impinj precisa dele.");
            return 1;
        }
        catch (Exception exception) when (exception is OctaneSdkException or SocketException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Erro: {exception.Message}");
            return 1;
        }
    }
}

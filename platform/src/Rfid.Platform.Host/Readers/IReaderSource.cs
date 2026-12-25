using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Host.Readers;

/// <summary>
/// Origem de leituras. <see cref="RunAsync"/> dura enquanto a conexão durar: terminar ou
/// lançar exceção significa que ela caiu, e o supervisor cuida de reconectar.
/// </summary>
public interface IReaderSource
{
    Task RunAsync(Action onConnected, Action<TagRead> onRead, CancellationToken cancellationToken);
}

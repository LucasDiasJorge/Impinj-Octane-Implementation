using System.Threading.Channels;

namespace Rfid.Platform.Host.Delivery;

/// <summary>Acorda o entregador quando há eventos novos na fila ou a configuração muda.</summary>
public sealed class DeliverySignal
{
    private readonly Channel<bool> _news = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private TaskCompletionSource _restart = NewRestart();

    public void Notify()
    {
        _news.Writer.TryWrite(true);
    }

    /// <summary>Encerra a espera entre tentativas: a configuração nova pode já resolver a falha.</summary>
    public void Restart()
    {
        Interlocked.Exchange(ref _restart, NewRestart()).TrySetResult();
        Notify();
    }

    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await _news.Reader.ReadAsync(cancellationToken);
    }

    /// <summary>Marca o ponto a partir do qual um <see cref="Restart"/> encerra a espera.</summary>
    public Task NextRestart => Volatile.Read(ref _restart).Task;

    private static TaskCompletionSource NewRestart()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

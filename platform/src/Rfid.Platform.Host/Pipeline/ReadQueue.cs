using System.Threading.Channels;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Host.Pipeline;

/// <summary>
/// Fila entre os callbacks dos leitores e o motor. O callback do SDK nunca bloqueia;
/// num pico que passe da capacidade, as leituras mais antigas saem primeiro.
/// </summary>
public sealed class ReadQueue
{
    private const int Capacity = 20_000;

    private readonly Channel<TagRead> _channel;
    private long _dropped;

    public ReadQueue()
    {
        BoundedChannelOptions options = new(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        };
        _channel = Channel.CreateBounded<TagRead>(options, _ => Interlocked.Increment(ref _dropped));
    }

    public long Dropped => Interlocked.Read(ref _dropped);

    public void Add(TagRead read)
    {
        _channel.Writer.TryWrite(read);
    }

    public bool TryTake(out TagRead? read)
    {
        return _channel.Reader.TryRead(out read);
    }
}

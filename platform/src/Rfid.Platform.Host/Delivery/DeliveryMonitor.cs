using Microsoft.Extensions.Options;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Delivery;

/// <summary>Situação da entrega, para o painel e para os insights.</summary>
public sealed class DeliveryMonitor
{
    private readonly PlatformStore _store;
    private readonly bool _enabled;
    private readonly Lock _gate = new();
    private DeliveryStatus _progress = new();

    public DeliveryMonitor(PlatformStore store, IOptions<PlatformOptions> options)
    {
        _store = store;
        _enabled = options.Value.Delivery.IsEnabled;
    }

    public DeliveryStatus Status
    {
        get
        {
            (int pending, int rejected, DateTimeOffset? oldest) = _store.GetOutboxStatus();

            lock (_gate)
            {
                return _progress with
                {
                    Enabled = _enabled,
                    Pending = pending,
                    Rejected = rejected,
                    OldestPendingAt = oldest
                };
            }
        }
    }

    public void RecordSuccess(int events, DateTimeOffset now)
    {
        Update(progress => progress with
        {
            Delivered = progress.Delivered + events,
            ConsecutiveFailures = 0,
            LastSuccessAt = now,
            NextAttemptAt = null,
            LastError = null
        });
    }

    public void RecordFailure(string error, DateTimeOffset nextAttemptAt)
    {
        Update(progress => progress with
        {
            ConsecutiveFailures = progress.ConsecutiveFailures + 1,
            LastError = error,
            NextAttemptAt = nextAttemptAt
        });
    }

    public void RecordDropped(int events)
    {
        Update(progress => progress with { Dropped = progress.Dropped + events });
    }

    private void Update(Func<DeliveryStatus, DeliveryStatus> change)
    {
        lock (_gate)
        {
            _progress = change(_progress);
        }
    }
}

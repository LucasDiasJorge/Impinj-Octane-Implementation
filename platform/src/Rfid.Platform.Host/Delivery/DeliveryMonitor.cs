using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Delivery;

/// <summary>Situação da entrega, para o painel, os insights e os relatórios.</summary>
public sealed class DeliveryMonitor
{
    private readonly PlatformStore _store;
    private readonly LiveOptions _options;
    private readonly Lock _gate = new();
    private readonly Dictionary<DateTimeOffset, DeliveryHour> _hours = [];
    private DeliveryStatus _progress = new();

    public DeliveryMonitor(PlatformStore store, LiveOptions options)
    {
        _store = store;
        _options = options;
    }

    public DeliveryStatus Status
    {
        get
        {
            (int pending, int rejected, DateTimeOffset? oldest) = _store.GetOutboxStatus();
            bool enabled = _options.Current.Delivery.IsEnabled;

            lock (_gate)
            {
                return _progress with
                {
                    Enabled = enabled,
                    Pending = pending,
                    Rejected = rejected,
                    OldestPendingAt = oldest,

                    // Pausada de propósito não é falha.
                    ConsecutiveFailures = enabled ? _progress.ConsecutiveFailures : 0
                };
            }
        }
    }

    public void RecordSuccess(IReadOnlyCollection<PlatformEvent> events, DateTimeOffset now)
    {
        Update(progress => progress with
        {
            Delivered = progress.Delivered + events.Count,
            ConsecutiveFailures = 0,
            LastSuccessAt = now,
            NextAttemptAt = null,
            LastError = null
        });
        Count(new DeliveryHour(now)
        {
            Requests = 1,
            Delivered = events.Count,
            DelaySeconds = events.Sum(platformEvent => Math.Max(0, (now - platformEvent.RecordedAt).TotalSeconds))
        });
    }

    public void RecordFailure(string error, DateTimeOffset now, TimeSpan retryIn)
    {
        Update(progress => progress with
        {
            ConsecutiveFailures = progress.ConsecutiveFailures + 1,
            LastError = error,
            NextAttemptAt = now + retryIn
        });
        Count(new DeliveryHour(now) { Requests = 1, Failures = 1 });
    }

    public void RecordRejection(DateTimeOffset now)
    {
        Count(new DeliveryHour(now) { Requests = 1, Rejected = 1 });
    }

    public void RecordDropped(int events)
    {
        Update(progress => progress with { Dropped = progress.Dropped + events });
    }

    /// <summary>Entrega os totais por hora acumulados desde a última chamada.</summary>
    public IReadOnlyList<DeliveryHour> DrainHours()
    {
        lock (_gate)
        {
            List<DeliveryHour> drained = _hours.Values.ToList();
            _hours.Clear();
            return drained;
        }
    }

    private void Count(DeliveryHour entry)
    {
        DateTimeOffset hour = new(entry.Hour.UtcTicks - (entry.Hour.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero);

        lock (_gate)
        {
            DeliveryHour total = _hours.GetValueOrDefault(hour) ?? new DeliveryHour(hour);
            _hours[hour] = total with
            {
                Delivered = total.Delivered + entry.Delivered,
                Requests = total.Requests + entry.Requests,
                Failures = total.Failures + entry.Failures,
                Rejected = total.Rejected + entry.Rejected,
                DelaySeconds = total.DelaySeconds + entry.DelaySeconds
            };
        }
    }

    private void Update(Func<DeliveryStatus, DeliveryStatus> change)
    {
        lock (_gate)
        {
            _progress = change(_progress);
        }
    }
}

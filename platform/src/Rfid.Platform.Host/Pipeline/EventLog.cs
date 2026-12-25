using System.Collections.Concurrent;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Pipeline;

/// <summary>
/// Porta única de publicação de eventos. Acumula em memória e grava em lote,
/// para reduzir escritas na memória flash do leitor.
/// </summary>
public sealed class EventLog
{
    private const int MaxUnsaved = 50_000;

    private readonly PlatformStore _store;
    private readonly DeliverySignal _signal;
    private readonly LiveOptions _options;
    private readonly ILogger<EventLog> _logger;
    private readonly ConcurrentQueue<PlatformEvent> _pending = new();
    private readonly Lock _flushGate = new();
    private List<PlatformEvent> _unsaved = [];

    public EventLog(PlatformStore store, DeliverySignal signal, LiveOptions options, ILogger<EventLog> logger)
    {
        _store = store;
        _signal = signal;
        _options = options;
        _logger = logger;
    }

    public void Publish(IEnumerable<PlatformEvent> events)
    {
        foreach (PlatformEvent platformEvent in events)
        {
            _pending.Enqueue(platformEvent);
        }
    }

    /// <summary>Grava o que estiver pendente. Se o banco falhar, os eventos ficam para a próxima tentativa.</summary>
    /// <returns>Verdadeiro se não sobrou nada por gravar.</returns>
    public bool Flush()
    {
        lock (_flushGate)
        {
            while (_pending.TryDequeue(out PlatformEvent? platformEvent))
            {
                _unsaved.Add(platformEvent);
            }

            if (_unsaved.Count == 0)
            {
                return true;
            }

            try
            {
                _store.Append(_unsaved, _options.Current.Delivery.ShouldDeliver);
                _unsaved = [];
                _signal.Notify();
                return true;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Falha ao gravar {Count} eventos; nova tentativa em seguida.", _unsaved.Count);

                if (_unsaved.Count > MaxUnsaved)
                {
                    int excess = _unsaved.Count - MaxUnsaved;
                    _unsaved.RemoveRange(0, excess);
                    _logger.LogCritical("{Count} eventos descartados: o banco não aceita gravação.", excess);
                }

                return false;
            }
        }
    }
}

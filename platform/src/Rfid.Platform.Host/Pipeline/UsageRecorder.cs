using Rfid.Platform.Core;
using Rfid.Platform.Core.Stats;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Host.Pipeline;

/// <summary>
/// Leva os contadores por hora da memória para o banco, de onde saem os relatórios.
/// Grava de minuto em minuto, e não a cada leitura, para poupar a memória flash do leitor.
/// </summary>
public sealed class UsageRecorder
{
    private readonly PlatformEngine _engine;
    private readonly DeliveryMonitor _delivery;
    private readonly PlatformStore _store;
    private readonly ILogger<UsageRecorder> _logger;
    private readonly Lock _gate = new();
    private List<MeterReading> _readings = [];
    private List<DeliveryHour> _deliveries = [];

    public UsageRecorder(PlatformEngine engine, DeliveryMonitor delivery, PlatformStore store, ILogger<UsageRecorder> logger)
    {
        _engine = engine;
        _delivery = delivery;
        _store = store;
        _logger = logger;
    }

    /// <summary>Se o banco falhar, os contadores ficam para a próxima chamada.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            MeterReading reading = _engine.DrainMeter();
            _deliveries.AddRange(_delivery.DrainHours());

            if (!reading.IsEmpty)
            {
                _readings.Add(reading);
            }

            if (_readings.Count == 0 && _deliveries.Count == 0)
            {
                return;
            }

            try
            {
                _store.AddUsage(_readings, _deliveries);
                _readings = [];
                _deliveries = [];
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Falha ao gravar os contadores dos relatórios; nova tentativa em seguida.");
            }
        }
    }
}

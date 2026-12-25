using System.Globalization;
using Impinj.Helpers;
using Impinj.OctaneSdk;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using ReaderSettings = Impinj.OctaneSdk.Settings;

namespace Rfid.Platform.Host.Readers;

/// <summary>
/// Leitor Impinj real, sobre o <see cref="ReaderSession"/> de Impinj.Helpers.
/// </summary>
internal sealed class OctaneReaderSource : IReaderSource
{
    private const uint KeepalivePeriodMs = 5_000;
    private const ushort MissedKeepalivesAllowed = 3;

    private static readonly TimeSpan SilenceLimit =
        TimeSpan.FromMilliseconds(KeepalivePeriodMs * (MissedKeepalivesAllowed + 1));

    private readonly string _id;
    private readonly ReaderOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OctaneReaderSource> _logger;

    public OctaneReaderSource(string id, ReaderOptions options, TimeProvider time, ILogger<OctaneReaderSource> logger)
    {
        _id = id;
        _options = options;
        _time = time;
        _logger = logger;
    }

    public async Task RunAsync(Action onConnected, Action<TagRead> onRead, CancellationToken cancellationToken)
    {
        WarnAboutSearchMode();

        ReaderSession session = new();
        TaskCompletionSource connectionLost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        long lastSignOfLife = _time.GetTimestamp();

        session.Reader.ConnectionLost += _ => connectionLost.TrySetResult();
        session.Reader.KeepaliveReceived += _ => Volatile.Write(ref lastSignOfLife, _time.GetTimestamp());
        session.OnTagsReported((_, report) =>
        {
            DateTimeOffset receivedAt = _time.GetUtcNow();

            foreach (Tag tag in report)
            {
                onRead(OctaneTagMapper.ToTagRead(_id, tag, receivedAt));
            }
        });

        try
        {
            // As chamadas do SDK são síncronas e podem esperar a rede.
            await Task.Run(() => session.Connect(_options.Hostname).Configure(Configure).Start(), cancellationToken);
            onConnected();

            while (true)
            {
                Task finished = await Task.WhenAny(
                    connectionLost.Task, Task.Delay(TimeSpan.FromMilliseconds(KeepalivePeriodMs), _time, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();

                if (finished == connectionLost.Task)
                {
                    throw new IOException("o leitor encerrou a conexão");
                }

                // Um cabo desligado não fecha o TCP; a falta de keepalive é o único sinal.
                if (_time.GetElapsedTime(Volatile.Read(ref lastSignOfLife)) > SilenceLimit)
                {
                    throw new TimeoutException("o leitor parou de responder ao keepalive");
                }
            }
        }
        finally
        {
            await Task.Run(() => Close(session), CancellationToken.None);
        }
    }

    private void Configure(ReaderSettings settings)
    {
        settings.Report.Mode = ReportMode.Individual;

        // O SDK só preenche estes campos quando são pedidos.
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludePeakRssi = true;
        settings.Report.IncludeFirstSeenTime = true;
        settings.Report.IncludeFastId = _options.FastId;

        settings.SearchMode = Enum.Parse<SearchMode>(_options.SearchMode, ignoreCase: true);
        settings.Session = _options.Session;

        settings.Keepalives.Enabled = true;
        settings.Keepalives.PeriodInMs = KeepalivePeriodMs;
        settings.Keepalives.EnableLinkMonitorMode = true;
        settings.Keepalives.LinkDownThreshold = MissedKeepalivesAllowed;

        settings.Antennas.DisableAll();

        foreach (int port in _options.EnabledAntennas)
        {
            AntennaConfig antenna = settings.Antennas.GetAntenna((ushort)port);
            string portKey = port.ToString(CultureInfo.InvariantCulture);

            antenna.IsEnabled = true;
            antenna.MaxTxPower = false;
            antenna.TxPowerInDbm = _options.AntennaPowerDbm.GetValueOrDefault(portKey, _options.TxPowerDbm);
            antenna.MaxRxSensitivity = _options.RxSensitivityDbm is null;

            if (_options.RxSensitivityDbm is { } sensitivity)
            {
                antenna.RxSensitivityInDbm = sensitivity;
            }
        }
    }

    private void WarnAboutSearchMode()
    {
        if (_options.SearchMode.StartsWith("Single", StringComparison.OrdinalIgnoreCase)
            || _options.SearchMode.Equals(nameof(SearchMode.TagFocus), StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Leitor {Reader} usa {SearchMode}: a tag cala depois de lida e a plataforma pode concluir que ela saiu. "
                + "Prefira DualTarget, ou aumente Presence:MinTimeoutSeconds e use Presence:MinReads = 1.",
                _id, _options.SearchMode);
        }
    }

    private void Close(ReaderSession session)
    {
        try
        {
            session.Dispose();
        }
        catch (Exception exception)
        {
            // A conexão já caiu; não há mais o que encerrar no leitor.
            _logger.LogDebug(exception, "Erro ao encerrar a sessão do leitor {Reader}.", _id);
        }
    }
}

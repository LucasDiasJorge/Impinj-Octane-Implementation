using Impinj.OctaneSdk;
using Service.Reader.Config.Interfaces;

namespace Service.Reader.Config;

public class ReaderConfiguration : IReaderConfiguration
{
    private readonly ImpinjReader _impinjReader;

    public ReaderConfiguration(ImpinjReader impinjReader)
    {
        _impinjReader = impinjReader;
    }

    public Settings SetConfig()
    {
        Settings settings = _impinjReader.QueryDefaultSettings();

        // O SDK só preenche estes campos quando são pedidos.
        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludeFirstSeenTime = true;

        // Por padrão o SDK liga todas as antenas, na potência máxima.
        settings.Antennas.DisableAll();
        settings.Antennas.GetAntenna(1).IsEnabled = true;
        settings.Antennas.GetAntenna(1).TxPowerInDbm = 24.0;

        return settings;
    }
}

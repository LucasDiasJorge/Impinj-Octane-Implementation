using Impinj.OctaneSdk;

namespace Impinj.Helpers;

/// <summary>
/// Configurações predefinidas para casos de uso comuns.
/// </summary>
public static class CommonSettings
{
    private const double DefaultTransmitPower = 20.0;
    private const double HighTransmitPower = 30.0;
    private const double DefaultReceiveSensitivity = -70.0;

    /// <summary>
    /// Configuração básica para leitura simples com uma antena.
    /// </summary>
    public static Action<Settings> BasicRead(double txPower = DefaultTransmitPower)
    {
        return settings =>
        {
            ConfigureBasicReportMode(settings);
            ConfigureSingleAntenna(settings, 1, txPower);
        };
    }

    /// <summary>
    /// Configuração para múltiplas antenas.
    /// </summary>
    public static Action<Settings> MultiAntenna(int[] antennas, double txPower = DefaultTransmitPower)
    {
        return settings =>
        {
            ConfigureBasicReportMode(settings);
            ConfigureMultipleAntennas(settings, antennas, txPower);
        };
    }

    /// <summary>
    /// Configuração com FastID para captura do TID.
    /// </summary>
    public static Action<Settings> WithFastId(double txPower = DefaultTransmitPower)
    {
        return settings =>
        {
            ConfigureBasicReportMode(settings);
            settings.Report.IncludeFastId = true;
            ConfigureSingleAntenna(settings, 1, txPower);
        };
    }

    /// <summary>
    /// Configuração otimizada para inventário completo.
    /// </summary>
    public static Action<Settings> Inventory(double txPower = HighTransmitPower)
    {
        return settings =>
        {
            ConfigureInventoryReportMode(settings);
            ConfigureInventorySearchMode(settings);
            ConfigureSingleAntennaWithSensitivity(settings, 1, txPower);
        };
    }

    /// <summary>
    /// Configuração para operações de escrita em tags.
    /// </summary>
    public static Action<Settings> ForWriting(ushort antenna = 1, double txPower = DefaultTransmitPower)
    {
        return settings =>
        {
            settings.Report.IncludeFastId = true;
            ConfigureSingleAntennaWithSensitivity(settings, antenna, txPower);
        };
    }

    private static void ConfigureBasicReportMode(Settings settings)
    {
        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludeFirstSeenTime = true;
    }

    private static void ConfigureInventoryReportMode(Settings settings)
    {
        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludeFirstSeenTime = true;
        settings.Report.IncludeLastSeenTime = true;
        settings.Report.IncludeSeenCount = true;
    }

    private static void ConfigureInventorySearchMode(Settings settings)
    {
        settings.SearchMode = SearchMode.DualTarget;
        settings.Session = 2;
    }

    private static void ConfigureSingleAntenna(Settings settings, ushort antenna, double txPower)
    {
        settings.Antennas.DisableAll();
        settings.Antennas.GetAntenna(antenna).IsEnabled = true;
        settings.Antennas.GetAntenna(antenna).TxPowerInDbm = txPower;
    }

    private static void ConfigureSingleAntennaWithSensitivity(Settings settings, ushort antenna, double txPower)
    {
        settings.Antennas.DisableAll();
        settings.Antennas.GetAntenna(antenna).IsEnabled = true;
        settings.Antennas.GetAntenna(antenna).TxPowerInDbm = txPower;
        settings.Antennas.GetAntenna(antenna).RxSensitivityInDbm = DefaultReceiveSensitivity;
    }

    private static void ConfigureMultipleAntennas(Settings settings, int[] antennas, double txPower)
    {
        settings.Antennas.DisableAll();

        foreach (int antennaNumber in antennas)
        {
            ushort antennaId = (ushort)antennaNumber;
            settings.Antennas.GetAntenna(antennaId).IsEnabled = true;
            settings.Antennas.GetAntenna(antennaId).TxPowerInDbm = txPower;
        }
    }
}


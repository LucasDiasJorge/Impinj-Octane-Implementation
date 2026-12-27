using Impinj.OctaneSdk;

namespace Impinj.Samples;

/// <summary>
/// Configurações predefinidas para casos de uso comuns.
/// </summary>
public static class CommonSettings
{
    /// <summary>
    /// Leitura simples: um aviso por leitura, com antena, sinal e hora.
    /// </summary>
    public static Action<Settings> BasicRead(ReaderConfig config)
    {
        return settings =>
        {
            ConfigureReport(settings);
            settings.Session = config.Session;
            EnableOnly(settings, config);
        };
    }

    /// <summary>
    /// Leitura com FastID: o TID vem junto com o EPC.
    /// </summary>
    public static Action<Settings> WithFastId(ReaderConfig config)
    {
        return BasicRead(config) + (settings => settings.Report.IncludeFastId = true);
    }

    /// <summary>
    /// Inventário completo: conta as leituras e usa toda a sensibilidade pedida.
    /// </summary>
    public static Action<Settings> Inventory(ReaderConfig config)
    {
        return BasicRead(config) + (settings =>
        {
            settings.Report.IncludeLastSeenTime = true;
            settings.Report.IncludeSeenCount = true;
            settings.SearchMode = SearchMode.DualTarget;
            SetSensitivity(settings, config);
        });
    }

    /// <summary>
    /// Gravação: precisa do TID para saber em que tag gravar.
    /// </summary>
    public static Action<Settings> ForWriting(ReaderConfig config)
    {
        return WithFastId(config) + (settings => SetSensitivity(settings, config));
    }

    private static void ConfigureReport(Settings settings)
    {
        // O SDK só preenche estes campos quando são pedidos; sem isso, vêm zerados.
        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludePeakRssi = true;
        settings.Report.IncludeFirstSeenTime = true;
    }

    private static void EnableOnly(Settings settings, ReaderConfig config)
    {
        // Por padrão o SDK liga todas as antenas, na potência máxima.
        settings.Antennas.DisableAll();

        foreach (ushort port in config.EnabledAntennas)
        {
            AntennaConfig antenna = settings.Antennas.GetAntenna(port);
            antenna.IsEnabled = true;
            antenna.TxPowerInDbm = config.TransmitPower;
        }
    }

    private static void SetSensitivity(Settings settings, ReaderConfig config)
    {
        foreach (ushort port in config.EnabledAntennas)
        {
            settings.Antennas.GetAntenna(port).RxSensitivityInDbm = config.ReceiveSensitivity;
        }
    }
}

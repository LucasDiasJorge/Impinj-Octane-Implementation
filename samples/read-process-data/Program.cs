using Impinj.OctaneSdk;
using Impinj.Samples;

namespace ReadProcessData;

/// <summary>
/// O básico do SDK, passo a passo: conectar, configurar, ler e encerrar.
/// Os outros samples fazem o mesmo com o ReaderSession, que encurta esta parte.
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        return Sample.Run(args, "<leitor> [--antenas 1] [--potencia 20]", Read);
    }

    private static void Read(SampleArgs args)
    {
        ReaderConfig config = args.Reader(transmitPower: 20);
        ImpinjReader reader = new();

        Console.WriteLine($"Conectando em {config.Hostname}...");
        reader.Connect(config.Hostname);

        try
        {
            reader.ApplySettings(CreateSettings(reader, config));
            reader.TagsReported += OnTagsReported;
            reader.Start();

            Console.WriteLine("Lendo tags... Pressione ENTER para parar.");
            Console.ReadLine();

            reader.Stop();
        }
        finally
        {
            reader.Disconnect();
        }
    }

    private static Settings CreateSettings(ImpinjReader reader, ReaderConfig config)
    {
        Settings settings = reader.QueryDefaultSettings();

        // Individual: um aviso por leitura. O SDK só preenche os campos pedidos aqui.
        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludePeakRssi = true;
        settings.Report.IncludeFirstSeenTime = true;
        settings.Session = config.Session;

        // Por padrão o SDK liga todas as antenas, na potência máxima.
        settings.Antennas.DisableAll();

        foreach (ushort port in config.EnabledAntennas)
        {
            AntennaConfig antenna = settings.Antennas.GetAntenna(port);
            antenna.IsEnabled = true;
            antenna.TxPowerInDbm = config.TransmitPower;
        }

        return settings;
    }

    private static void OnTagsReported(ImpinjReader sender, TagReport report)
    {
        foreach (Tag tag in report)
        {
            Console.WriteLine(
                $"EPC: {tag.Epc} | Antena: {tag.AntennaPortNumber} | {tag.PeakRssiInDbm:0.0} dBm | {tag.FirstSeenTime.LocalDateTime:HH:mm:ss.fff}");
        }
    }
}

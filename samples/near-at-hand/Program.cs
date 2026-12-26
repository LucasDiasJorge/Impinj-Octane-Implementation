using Impinj.OctaneSdk;

namespace NearAtHand;

/// <summary>
/// Leitura com FastID - captura TID junto com EPC.
/// O TID é o identificador único de fábrica, imutável.
/// </summary>
internal static class Program
{
    private const string ReaderIp = "10.0.1.173";
    private const double TransmitPower = 20.0;
    private const ushort ActiveAntenna = 3;

    public static void Main()
    {
        ImpinjReader reader = new ImpinjReader();

        try
        {
            ConnectToReader(reader);
            ConfigureReaderWithFastId(reader);
            RegisterTagHandler(reader);
            StartReading(reader);

            WaitForUserInput();

            StopAndDisconnect(reader);
        }
        catch (OctaneSdkException exception)
        {
            Console.WriteLine($"Erro SDK: {exception.Message}");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"Erro: {exception.Message}");
        }
    }

    private static void ConnectToReader(ImpinjReader reader)
    {
        Console.WriteLine("Conectando ao leitor...");
        reader.Connect(ReaderIp);
    }

    private static void ConfigureReaderWithFastId(ImpinjReader reader)
    {
        Settings settings = reader.QueryDefaultSettings();

        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludeFirstSeenTime = true;
        settings.Report.IncludeFastId = true;
        settings.Session = 1;

        settings.Antennas.DisableAll();
        settings.Antennas.GetAntenna(ActiveAntenna).IsEnabled = true;
        settings.Antennas.GetAntenna(ActiveAntenna).TxPowerInDbm = TransmitPower;

        reader.ApplySettings(settings);
    }

    private static void RegisterTagHandler(ImpinjReader reader)
    {
        reader.TagsReported += OnTagsReported;
    }

    private static void OnTagsReported(ImpinjReader sender, TagReport report)
    {
        foreach (Tag tag in report)
        {
            PrintTagWithTid(tag);
        }
    }

    private static void PrintTagWithTid(Tag tag)
    {
        string epc = tag.Epc.ToString();
        string tid = tag.Tid.ToHexWordString();
        ushort antenna = tag.AntennaPortNumber;

        Console.WriteLine($"EPC: {epc}");
        Console.WriteLine($"TID: {tid}");
        Console.WriteLine($"Antena: {antenna}");
        Console.WriteLine("---");
    }

    private static void StartReading(ImpinjReader reader)
    {
        reader.Start();
        Console.WriteLine("Lendo tags com TID... Pressione ENTER pra parar.");
    }

    private static void WaitForUserInput()
    {
        Console.ReadLine();
    }

    private static void StopAndDisconnect(ImpinjReader reader)
    {
        reader.Stop();
        reader.Disconnect();
    }
}



using Impinj.OctaneSdk;

namespace ReadProcessData;

internal static class Program
{
    private const string ReaderIp = "10.0.1.122";
    private const double TransmitPower = 30.0;
    private const ushort ActiveAntenna = 4;

    public static void Main()
    {
        ImpinjReader reader = new ImpinjReader();

        try
        {
            ConnectToReader(reader);
            ConfigureReader(reader);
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

    private static void ConfigureReader(ImpinjReader reader)
    {
        Settings settings = reader.QueryDefaultSettings();
        
        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludeFirstSeenTime = true;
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
            PrintTagInfo(tag);
        }
    }

    private static void PrintTagInfo(Tag tag)
    {
        string epc = tag.Epc.ToString();
        ushort antenna = tag.AntennaPortNumber;
        string timestamp = tag.FirstSeenTime.ToString();

        Console.WriteLine($"EPC: {epc} | Antena: {antenna} | {timestamp}");
    }

    private static void StartReading(ImpinjReader reader)
    {
        reader.Start();
        Console.WriteLine("Lendo tags... Pressione ENTER pra parar.");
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



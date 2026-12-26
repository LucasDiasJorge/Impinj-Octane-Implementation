using Impinj.Helpers.Models;
using Impinj.OctaneSdk;

namespace InventoryToCsv;

/// <summary>
/// Realiza inventário de tags RFID e exporta para arquivo CSV.
/// </summary>
internal static class Program
{
    private const string ReaderIp = "192.168.1.100";
    private const double TransmitPower = 30.0;
    private const double ReceiveSensitivity = -70.0;
    private const int MinEpcLength = 6;

    private static readonly string OutputPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "rfid_inventory.csv");

    private static readonly Dictionary<string, TagInventoryInfo> Inventory = new();
    private static readonly object InventoryLock = new();

    public static void Main()
    {
        ImpinjReader reader = new ImpinjReader();

        try
        {
            ConnectToReader(reader);
            ConfigureReaderForInventory(reader);
            RegisterTagHandler(reader);
            StartInventory(reader);

            WaitForUserInput();

            StopAndDisconnect(reader);
            ExportInventoryToCsv();

            PrintExportSummary();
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

    private static void ConfigureReaderForInventory(ImpinjReader reader)
    {
        Settings settings = reader.QueryDefaultSettings();

        ConfigureReportMode(settings);
        ConfigureSearchMode(settings);
        ConfigureAntenna(settings);

        reader.ApplySettings(settings);
    }

    private static void ConfigureReportMode(Settings settings)
    {
        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeAntennaPortNumber = true;
        settings.Report.IncludeFirstSeenTime = true;
        settings.Report.IncludeLastSeenTime = true;
        settings.Report.IncludeSeenCount = true;
    }

    private static void ConfigureSearchMode(Settings settings)
    {
        settings.SearchMode = SearchMode.DualTarget;
        settings.Session = 2;
    }

    private static void ConfigureAntenna(Settings settings)
    {
        settings.Antennas.DisableAll();
        settings.Antennas.GetAntenna(1).IsEnabled = true;
        settings.Antennas.GetAntenna(1).TxPowerInDbm = TransmitPower;
        settings.Antennas.GetAntenna(1).RxSensitivityInDbm = ReceiveSensitivity;
    }

    private static void RegisterTagHandler(ImpinjReader reader)
    {
        reader.TagsReported += OnTagsReported;
    }

    private static void OnTagsReported(ImpinjReader sender, TagReport report)
    {
        foreach (Tag tag in report)
        {
            ProcessTagForInventory(tag);
        }
    }

    private static void ProcessTagForInventory(Tag tag)
    {
        string epc = tag.Epc.ToString();

        if (IsInvalidEpc(epc))
        {
            return;
        }

        lock (InventoryLock)
        {
            UpdateOrAddTag(tag, epc);
        }
    }

    private static bool IsInvalidEpc(string epc)
    {
        return epc.Length < MinEpcLength;
    }

    private static void UpdateOrAddTag(Tag tag, string epc)
    {
        if (Inventory.TryGetValue(epc, out TagInventoryInfo? existingTag))
        {
            UpdateExistingTag(existingTag, tag);
        }
        else
        {
            AddNewTag(epc, tag);
        }
    }

    private static void UpdateExistingTag(TagInventoryInfo existingTag, Tag tag)
    {
        existingTag.LastSeen = DateTime.UtcNow;
        existingTag.SeenCount += tag.TagSeenCount;
    }

    private static void AddNewTag(string epc, Tag tag)
    {
        TagInventoryInfo newTag = new TagInventoryInfo
        {
            Epc = epc,
            Antenna = tag.AntennaPortNumber,
            FirstSeen = DateTime.UtcNow,
            LastSeen = DateTime.UtcNow,
            SeenCount = tag.TagSeenCount
        };

        Inventory[epc] = newTag;
        Console.WriteLine($"Nova tag: {epc}");
    }

    private static void StartInventory(ImpinjReader reader)
    {
        reader.Start();
        Console.WriteLine("Fazendo inventário... Pressione ENTER pra parar e exportar.");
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

    private static void ExportInventoryToCsv()
    {
        using StreamWriter writer = new StreamWriter(OutputPath);

        WriteCsvHeader(writer);
        WriteCsvData(writer);
    }

    private static void WriteCsvHeader(StreamWriter writer)
    {
        writer.WriteLine("EPC,Antena,Primeira Leitura,Ultima Leitura,Total Leituras");
    }

    private static void WriteCsvData(StreamWriter writer)
    {
        IOrderedEnumerable<TagInventoryInfo> sortedTags = Inventory.Values.OrderByDescending(tag => tag.SeenCount);

        foreach (TagInventoryInfo tag in sortedTags)
        {
            string line = FormatTagAsCsvLine(tag);
            writer.WriteLine(line);
        }
    }

    private static string FormatTagAsCsvLine(TagInventoryInfo tag)
    {
        string firstSeen = tag.FirstSeen.ToString("yyyy-MM-dd HH:mm:ss");
        string lastSeen = tag.LastSeen.ToString("yyyy-MM-dd HH:mm:ss");

        return $"{tag.Epc},{tag.Antenna},{firstSeen},{lastSeen},{tag.SeenCount}";
    }

    private static void PrintExportSummary()
    {
        int totalTags = Inventory.Count;
        Console.WriteLine($"Exportado {totalTags} tags pra: {OutputPath}");
    }
}

using Impinj.OctaneSdk;
using System.Collections.Concurrent;

namespace GpoFindPrefix;

/// <summary>
/// Filtra tags por prefixo e conta leituras por EPC.
/// </summary>
internal static class Program
{
    private const string ReaderIp = "10.0.1.122";
    private const string EpcPrefix = "E280";
    private const double TransmitPower = 30.0;

    private static readonly ConcurrentDictionary<string, int> TagReadCounts = new();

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
            PrintResults();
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

        ConfigureAntennas(settings);

        reader.ApplySettings(settings);
    }

    private static void ConfigureAntennas(Settings settings)
    {
        settings.Antennas.DisableAll();

        settings.Antennas.GetAntenna(1).IsEnabled = true;
        settings.Antennas.GetAntenna(1).TxPowerInDbm = TransmitPower;

        settings.Antennas.GetAntenna(3).IsEnabled = true;
        settings.Antennas.GetAntenna(3).TxPowerInDbm = TransmitPower;
    }

    private static void RegisterTagHandler(ImpinjReader reader)
    {
        reader.TagsReported += OnTagsReported;
    }

    private static void OnTagsReported(ImpinjReader sender, TagReport report)
    {
        foreach (Tag tag in report)
        {
            ProcessTagIfMatchesPrefix(tag);
        }
    }

    private static void ProcessTagIfMatchesPrefix(Tag tag)
    {
        string epc = tag.Epc.ToString();
        bool matchesPrefix = epc.StartsWith(EpcPrefix, StringComparison.OrdinalIgnoreCase);

        if (matchesPrefix)
        {
            IncrementTagCount(epc);
        }
    }

    private static void IncrementTagCount(string epc)
    {
        TagReadCounts.AddOrUpdate(epc, 1, (_, currentCount) => currentCount + 1);
    }

    private static void StartReading(ImpinjReader reader)
    {
        reader.Start();
        Console.WriteLine($"Filtrando tags com prefixo '{EpcPrefix}'...");
        Console.WriteLine("Pressione ENTER pra ver resultado...");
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

    private static void PrintResults()
    {
        Console.WriteLine("\n=== RESULTADO ===");

        IOrderedEnumerable<KeyValuePair<string, int>> sortedTags = TagReadCounts.OrderBy(pair => pair.Key);

        foreach (KeyValuePair<string, int> tagEntry in sortedTags)
        {
            Console.WriteLine($"{tagEntry.Key} -> {tagEntry.Value} leituras");
        }

        int uniqueTagCount = TagReadCounts.Count;
        Console.WriteLine($"\nTotal: {uniqueTagCount} tags únicas");
    }
}



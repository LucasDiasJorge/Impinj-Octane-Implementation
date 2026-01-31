using Impinj.OctaneSdk;
using System.Collections.Concurrent;

namespace TagCounterPrefix;

/// <summary>
/// Contador de tags únicas filtradas por prefixo do EPC.
/// Exibe contagem periódica durante a leitura.
/// </summary>
internal static class Program
{
    private const double TransmitPower = 22.0;
    private const int DisplayIntervalMs = 5000;
    private const int MaxTagsToDisplay = 50;

    private static readonly ConcurrentDictionary<string, bool> UniqueTags = new();
    private static volatile bool IsRunning = true;
    private static string ConfiguredPrefix = string.Empty;

    public static void Main()
    {
        string readerIp = PromptForInput("IP do leitor", "10.0.1.122");
        ConfiguredPrefix = PromptForInput("Prefixo das tags (ex: E280)", "");

        ImpinjReader reader = new ImpinjReader();

        try
        {
            ConnectToReader(reader, readerIp);
            ConfigureReader(reader);
            RegisterTagHandler(reader);
            StartReading(reader);
            StartDisplayThread();

            WaitForUserInput();

            StopReading();
            StopAndDisconnect(reader);
            PrintFinalResults();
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

    private static string PromptForInput(string prompt, string defaultValue)
    {
        Console.Write($"{prompt}: ");
        string? input = Console.ReadLine()?.Trim();

        return string.IsNullOrEmpty(input) ? defaultValue : input;
    }

    private static void ConnectToReader(ImpinjReader reader, string readerIp)
    {
        Console.WriteLine("Conectando ao leitor...");
        reader.Connect(readerIp);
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
        bool matchesPrefix = epc.StartsWith(ConfiguredPrefix, StringComparison.OrdinalIgnoreCase);

        if (matchesPrefix)
        {
            UniqueTags.TryAdd(epc, true);
        }
    }

    private static void StartReading(ImpinjReader reader)
    {
        reader.Start();
    }

    private static void StartDisplayThread()
    {
        Thread displayThread = new Thread(DisplayTagCountPeriodically);
        displayThread.Start();

        Console.WriteLine("Pressione ENTER pra parar e ver o resultado final...");
    }

    private static void DisplayTagCountPeriodically()
    {
        while (IsRunning)
        {
            int currentCount = UniqueTags.Count;
            Console.WriteLine($"Tags únicas com prefixo '{ConfiguredPrefix}': {currentCount}");

            Thread.Sleep(DisplayIntervalMs);
        }
    }

    private static void WaitForUserInput()
    {
        Console.ReadLine();
    }

    private static void StopReading()
    {
        IsRunning = false;
    }

    private static void StopAndDisconnect(ImpinjReader reader)
    {
        reader.Stop();
        reader.Disconnect();
    }

    private static void PrintFinalResults()
    {
        Console.WriteLine();
        Console.WriteLine("=== RESULTADO FINAL ===");

        int totalCount = UniqueTags.Count;
        Console.WriteLine($"Total de tags únicas com prefixo '{ConfiguredPrefix}': {totalCount}");

        if (totalCount > 0 && totalCount <= MaxTagsToDisplay)
        {
            PrintAllFoundTags();
        }
    }

    private static void PrintAllFoundTags()
    {
        Console.WriteLine("\nTags encontradas:");

        IOrderedEnumerable<string> sortedEpcs = UniqueTags.Keys.OrderBy(epc => epc);

        foreach (string epc in sortedEpcs)
        {
            Console.WriteLine($"  {epc}");
        }
    }
}



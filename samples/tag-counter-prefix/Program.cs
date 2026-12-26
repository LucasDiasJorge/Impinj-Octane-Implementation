using Impinj.Helpers;
using Impinj.OctaneSdk;
using Impinj.Samples;

namespace TagCounterPrefix;

/// <summary>
/// Contador de tags únicas, com filtro opcional por prefixo do EPC.
/// Mostra o total de tempos em tempos durante a leitura.
/// </summary>
internal static class Program
{
    private const int MaxTagsToDisplay = 50;

    private static readonly TimeSpan DisplayInterval = TimeSpan.FromSeconds(5);

    public static int Main(string[] args)
    {
        return Sample.Run(args, "<leitor> [--prefixo E280] [--antenas 1] [--potencia 22]", Count);
    }

    private static void Count(SampleArgs args)
    {
        ReaderConfig config = args.Reader(transmitPower: 22);
        string prefix = args.Text("--prefixo", string.Empty);
        TagAccumulator tags = new(prefix);

        using (ReaderSession session = new())
        {
            session.Connect(config.Hostname)
                .Configure(CommonSettings.BasicRead(config))
                .OnTagsReported((_, report) => AddAll(tags, report))
                .Start();

            using Timer display = new(_ => Console.WriteLine(Describe(tags, prefix)), null, DisplayInterval, DisplayInterval);
            session.WaitForEnter("Contando... Pressione ENTER para parar e ver o resultado final.");
        }

        PrintFinalResults(tags, prefix);
    }

    private static void AddAll(TagAccumulator tags, TagReport report)
    {
        foreach (Tag tag in report)
        {
            tags.Add(tag);
        }
    }

    private static string Describe(TagAccumulator tags, string prefix)
    {
        return prefix.Length == 0 ? $"Tags únicas: {tags.UniqueCount}" : $"Tags únicas com prefixo '{prefix}': {tags.UniqueCount}";
    }

    private static void PrintFinalResults(TagAccumulator tags, string prefix)
    {
        Console.WriteLine("\n=== RESULTADO FINAL ===");
        Console.WriteLine(Describe(tags, prefix));

        if (tags.UniqueCount > MaxTagsToDisplay)
        {
            return;
        }

        foreach (TagStats tag in tags.Tags.OrderBy(tag => tag.Epc))
        {
            Console.WriteLine($"  {tag.Epc}");
        }
    }
}

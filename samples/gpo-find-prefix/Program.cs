using Impinj.Helpers;
using Impinj.OctaneSdk;
using Impinj.Samples;

namespace GpoFindPrefix;

/// <summary>
/// Filtra tags por prefixo e conta as leituras de cada EPC.
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        return Sample.Run(args, "<leitor> [--prefixo E280] [--antenas 1] [--potencia 30]", Count);
    }

    private static void Count(SampleArgs args)
    {
        ReaderConfig config = args.Reader(transmitPower: 30);
        string prefix = args.Text("--prefixo", "E280");
        TagAccumulator tags = new(prefix);

        using (ReaderSession session = new())
        {
            session.Connect(config.Hostname)
                .Configure(CommonSettings.BasicRead(config))
                .OnTagsReported((_, report) => AddAll(tags, report))
                .Start()
                .WaitForEnter($"Filtrando tags com prefixo '{prefix}'... Pressione ENTER para ver o resultado.");
        }

        PrintResults(tags);
    }

    private static void AddAll(TagAccumulator tags, TagReport report)
    {
        foreach (Tag tag in report)
        {
            tags.Add(tag);
        }
    }

    private static void PrintResults(TagAccumulator tags)
    {
        Console.WriteLine("\n=== RESULTADO ===");

        foreach (TagStats tag in tags.Tags.OrderBy(tag => tag.Epc))
        {
            Console.WriteLine($"{tag.Epc} -> {tag.SeenCount} leituras");
        }

        Console.WriteLine($"\nTotal: {tags.UniqueCount} tags únicas");
    }
}

using Impinj.Helpers;
using Impinj.OctaneSdk;
using Impinj.Samples;

namespace WriteTagData;

/// <summary>
/// Gravação de EPCs em tags identificadas pelo TID.
/// CUIDADO: o EPC antigo é sobrescrito.
/// </summary>
internal static class Program
{
    private const string Confirmation = "GRAVAR";

    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(15);

    public static int Main(string[] args)
    {
        return Sample.Run(args, "<leitor> [--arquivo epcs.txt] [--antenas 1] [--potencia 20]", Write);
    }

    private static void Write(SampleArgs args)
    {
        ReaderConfig config = args.Reader(transmitPower: 20);
        string path = args.Text("--arquivo", "epcs.txt");
        Dictionary<string, TagEncodeInfo> tags = EncodeFile.Load(path);

        if (tags.Count == 0)
        {
            Console.WriteLine($"Nenhuma tag em {path}. O próprio arquivo explica o formato.");
            return;
        }

        if (!Confirm(tags.Values))
        {
            Console.WriteLine("Nada foi gravado.");
            return;
        }

        using (ReaderSession session = new())
        {
            TagEncoder encoder = new(tags);
            session.Reader.TagOpComplete += encoder.OnTagOpComplete;

            session.Connect(config.Hostname)
                .Configure(CommonSettings.ForWriting(config))
                .OnTagsReported(encoder.OnTagsReported)
                .Start();

            Console.WriteLine("Coloque as tags na antena do leitor...");
            encoder.WaitForCompletion(WriteTimeout);
        }

        PrintResults(tags.Values);
    }

    private static bool Confirm(IEnumerable<TagEncodeInfo> tags)
    {
        foreach (TagEncodeInfo tag in tags)
        {
            Console.WriteLine($"TID {tag.Tid}: {tag.CurrentEpc} -> {tag.NewEpc}");
        }

        Console.Write($"Isto sobrescreve o EPC destas tags. Digite {Confirmation} para continuar: ");
        return Console.ReadLine()?.Trim() == Confirmation;
    }

    private static void PrintResults(IReadOnlyCollection<TagEncodeInfo> tags)
    {
        Console.WriteLine("\n=== RESULTADO ===");
        Console.WriteLine($"Gravadas: {tags.Count(tag => tag.Encoded)} de {tags.Count}");

        foreach (TagEncodeInfo tag in tags)
        {
            Console.WriteLine($"TID {tag.Tid}: {(tag.Encoded ? $"OK, agora é {tag.NewEpc}" : $"não gravada, {tag.Problem}")}");
        }
    }
}

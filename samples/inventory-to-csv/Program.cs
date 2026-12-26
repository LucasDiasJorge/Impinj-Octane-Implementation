using Impinj.Helpers;
using Impinj.OctaneSdk;
using Impinj.Samples;

namespace InventoryToCsv;

/// <summary>
/// Faz o inventário das tags e exporta para um arquivo CSV.
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        return Sample.Run(args, "<leitor> [--saida inventario.csv] [--antenas 1] [--potencia 30]", TakeInventory);
    }

    private static void TakeInventory(SampleArgs args)
    {
        // Sessão 2: a tag demora mais para responder de novo, e sobra tempo para as outras.
        ReaderConfig config = args.Reader(transmitPower: 30, session: 2);
        string output = Path.GetFullPath(args.Text("--saida", "inventario.csv"));
        TagAccumulator inventory = new();

        using (ReaderSession session = new())
        {
            session.Connect(config.Hostname)
                .Configure(CommonSettings.Inventory(config))
                .OnTagsReported((_, report) => AddAll(inventory, report))
                .Start()
                .WaitForEnter("Fazendo inventário... Pressione ENTER para parar e exportar.");
        }

        CsvExporter.Export(output, inventory.Tags);
    }

    private static void AddAll(TagAccumulator inventory, TagReport report)
    {
        foreach (Tag tag in report)
        {
            if (inventory.Add(tag))
            {
                Console.WriteLine($"Nova tag: {tag.Epc}");
            }
        }
    }
}

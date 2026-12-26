using Impinj.Helpers;
using Impinj.OctaneSdk;
using Impinj.Samples;

namespace NearAtHand;

/// <summary>
/// Leitura com FastID: o TID vem junto com o EPC.
/// O TID é o identificador gravado pelo fabricante do chip, e não muda.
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

        using ReaderSession session = new();
        session.Connect(config.Hostname)
            .Configure(CommonSettings.WithFastId(config))
            .OnTagsReported(OnTagsReported)
            .Start()
            .WaitForEnter("Lendo tags com TID... Pressione ENTER para parar.");
    }

    private static void OnTagsReported(ImpinjReader sender, TagReport report)
    {
        foreach (Tag tag in report)
        {
            // Nem todo chip tem FastID.
            string tid = tag.IsFastIdPresent ? tag.Tid.ToHexWordString() : "não informado";

            Console.WriteLine($"EPC: {tag.Epc}");
            Console.WriteLine($"TID: {tid}");
            Console.WriteLine($"Antena: {tag.AntennaPortNumber}");
            Console.WriteLine("---");
        }
    }
}

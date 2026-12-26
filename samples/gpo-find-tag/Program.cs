using Impinj.Helpers;
using Impinj.OctaneSdk;
using Impinj.Samples;

namespace GpoFindTag;

/// <summary>
/// Ativa uma saída (GPO) quando encontra tags específicas.
/// Útil para acionar cancelas, alarmes, LEDs etc. Também mostra as mudanças nas entradas (GPI).
/// </summary>
internal static class Program
{
    private const int PulseDurationMs = 2000;
    private const ushort GpoPort = 1;

    private static readonly SemaphoreSlim GpoLock = new(1, 1);

    public static int Main(string[] args)
    {
        return Sample.Run(args, "<leitor> --tags E28011606000020400001234,E2801160... [--antenas 1] [--potencia 10]", Watch);
    }

    private static void Watch(SampleArgs args)
    {
        ReaderConfig config = args.Reader(transmitPower: 10);
        HashSet<string> targets = args.Required("--tags").Split(',').Select(EpcText.Normalize).ToHashSet();

        using ReaderSession session = new();
        session.Connect(config.Hostname)
            .Configure(CommonSettings.BasicRead(config) + (settings => settings.Gpis.EnableAll()))
            .OnGpiChanged((_, gpi) => Console.WriteLine($"GPI {gpi.PortNumber} -> {gpi.State}"))
            .OnTagsReported((reader, report) => LookForTargets(reader, report, targets))
            .Start()
            .WaitForEnter($"Procurando {targets.Count} tag(s)... Pressione ENTER para parar.");

        // Se parar no meio de um pulso, a cancela não pode ficar aberta.
        session.Reader.SetGpo(GpoPort, false);
    }

    private static void LookForTargets(ImpinjReader reader, TagReport report, HashSet<string> targets)
    {
        foreach (Tag tag in report)
        {
            Console.WriteLine($"EPC: {tag.Epc} | Antena: {tag.AntennaPortNumber}");

            if (targets.Contains(tag.Epc.ToHexString()))
            {
                Console.WriteLine($">>> TAG ALVO ENCONTRADA: {tag.Epc}");

                // Sem esperar: as próximas leituras não ficam presas durante o pulso.
                _ = PulseAsync(reader);
            }
        }
    }

    private static async Task PulseAsync(ImpinjReader reader)
    {
        if (!await GpoLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            Console.WriteLine($"GPO {GpoPort} -> HIGH");
            reader.SetGpo(GpoPort, true);

            await Task.Delay(PulseDurationMs);

            Console.WriteLine($"GPO {GpoPort} -> LOW");
            reader.SetGpo(GpoPort, false);
        }
        catch (OctaneSdkException exception)
        {
            Console.Error.WriteLine($"A saída {GpoPort} não respondeu: {exception.Message}");
        }
        finally
        {
            GpoLock.Release();
        }
    }
}

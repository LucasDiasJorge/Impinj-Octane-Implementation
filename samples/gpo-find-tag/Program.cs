using Impinj.OctaneSdk;

namespace GpoFindTag;

/// <summary>
/// Ativa GPO quando encontra tags específicas.
/// Útil pra acionar cancelas, alarmes, LEDs, etc.
/// </summary>
internal static class Program
{
    private const string ReaderIp = "10.0.1.151";
    private const double TransmitPower = 10.0;
    private const int GpoPulseDurationMs = 2000;
    private const ushort GpoPort = 1;

    private static readonly HashSet<string> TargetTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "CC00 0000 0002 2024 0001 5011",
        "E280 1190 A503 0068 DEE2 4611",
        "E280 1190 A503 0063 9EF8 11E2"
    };

    private static readonly SemaphoreSlim GpoLock = new(1, 1);

    public static void Main()
    {
        ImpinjReader reader = new ImpinjReader();

        try
        {
            ConnectToReader(reader);
            ConfigureReader(reader);
            RegisterEventHandlers(reader);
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
        settings.Gpis.EnableAll();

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

    private static void RegisterEventHandlers(ImpinjReader reader)
    {
        reader.GpiChanged += OnGpiChanged;
        reader.TagsReported += OnTagsReported;
    }

    private static void OnGpiChanged(ImpinjReader sender, GpiEvent gpiEvent)
    {
        ushort portNumber = gpiEvent.PortNumber;
        bool state = gpiEvent.State;
        Console.WriteLine($"GPI {portNumber} -> {state}");
    }

    private static async void OnTagsReported(ImpinjReader sender, TagReport report)
    {
        foreach (Tag tag in report)
        {
            ProcessTag(tag);

            if (IsTargetTag(tag))
            {
                await ActivateGpoPulseAsync(sender);
            }
        }
    }

    private static void ProcessTag(Tag tag)
    {
        string epc = tag.Epc.ToString();
        ushort antenna = tag.AntennaPortNumber;
        Console.WriteLine($"EPC: {epc} | Antena: {antenna}");
    }

    private static bool IsTargetTag(Tag tag)
    {
        string epc = tag.Epc.ToString();
        bool isTarget = TargetTags.Contains(epc);

        if (isTarget)
        {
            Console.WriteLine($">>> TAG ALVO ENCONTRADA: {epc}");
        }

        return isTarget;
    }

    private static async Task ActivateGpoPulseAsync(ImpinjReader reader)
    {
        bool acquired = await GpoLock.WaitAsync(0);

        if (!acquired)
        {
            Console.WriteLine("GPO já ativo, ignorando...");
            return;
        }

        try
        {
            await ExecuteGpoPulseAsync(reader);
        }
        finally
        {
            GpoLock.Release();
        }
    }

    private static async Task ExecuteGpoPulseAsync(ImpinjReader reader)
    {
        Console.WriteLine($"GPO {GpoPort} -> HIGH");
        reader.SetGpo(GpoPort, true);

        await Task.Delay(GpoPulseDurationMs);

        Console.WriteLine($"GPO {GpoPort} -> LOW");
        reader.SetGpo(GpoPort, false);
    }

    private static void StartReading(ImpinjReader reader)
    {
        reader.Start();
        Console.WriteLine("Procurando tags alvo... Pressione ENTER pra parar.");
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



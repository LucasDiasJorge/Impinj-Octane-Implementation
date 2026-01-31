using Impinj.Helpers.Models;
using Impinj.OctaneSdk;

namespace WriteTagData;

/// <summary>
/// Gravação de EPCs em tags RFID identificadas pelo TID.
/// CUIDADO: sobrescreve o EPC da tag permanentemente.
/// </summary>
internal static class Program
{
    private const string ReaderIp = "10.0.1.122";
    private const int TimeoutSeconds = 5;
    private const double TransmitPower = 20.0;
    private const double ReceiveSensitivity = -70.0;
    private const ushort ActiveAntenna = 4;
    private const int WriteOperationId = 1;

    private static readonly Dictionary<string, TagEncodeInfo> TagsToEncode = new();
    private static DateTime OperationStartTime;

    public static void Main()
    {
        LoadTagsFromFile("epcs.txt");

        if (TagsToEncode.Count == 0)
        {
            PrintNoTagsConfiguredMessage();
            return;
        }

        ExecuteWriteOperation();
    }

    private static void LoadTagsFromFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            Console.WriteLine($"Arquivo {filePath} não encontrado.");
            return;
        }

        string[] lines = File.ReadAllLines(filePath);

        foreach (string line in lines)
        {
            ProcessConfigLine(line);
        }
    }

    private static void ProcessConfigLine(string line)
    {
        bool isEmptyOrComment = string.IsNullOrWhiteSpace(line) || line.StartsWith('#');

        if (isEmptyOrComment)
        {
            return;
        }

        Console.WriteLine($"Linha carregada: {line}");
        // Formato esperado: TID,EPC_ATUAL,NOVO_EPC
    }

    private static void PrintNoTagsConfiguredMessage()
    {
        Console.WriteLine("Nenhuma tag configurada pra gravação.");
        Console.WriteLine("Adicione tags no arquivo epcs.txt ou modifique o código.");
    }

    private static void ExecuteWriteOperation()
    {
        ImpinjReader reader = new ImpinjReader();

        try
        {
            ConnectToReader(reader);
            ConfigureReaderForWriting(reader);
            RegisterEventHandlers(reader);
            StartWriteProcess(reader);

            WaitForWriteCompletion();

            StopAndDisconnect(reader);
            PrintWriteResults();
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

    private static void ConfigureReaderForWriting(ImpinjReader reader)
    {
        Settings settings = reader.QueryDefaultSettings();

        settings.Report.IncludeFastId = true;

        settings.Antennas.DisableAll();
        settings.Antennas.GetAntenna(ActiveAntenna).IsEnabled = true;
        settings.Antennas.GetAntenna(ActiveAntenna).TxPowerInDbm = TransmitPower;
        settings.Antennas.GetAntenna(ActiveAntenna).RxSensitivityInDbm = ReceiveSensitivity;

        reader.ApplySettings(settings);
    }

    private static void RegisterEventHandlers(ImpinjReader reader)
    {
        reader.TagsReported += OnTagsReported;
        reader.TagOpComplete += OnTagOperationComplete;
    }

    private static void OnTagsReported(ImpinjReader reader, TagReport report)
    {
        foreach (Tag tag in report)
        {
            ProcessDetectedTag(reader, tag);

            if (IsOperationTimedOut())
            {
                break;
            }
        }
    }

    private static void ProcessDetectedTag(ImpinjReader reader, Tag tag)
    {
        string tid = tag.Tid.ToHexString();
        string epc = tag.Epc.ToString();

        Console.WriteLine($"Tag encontrada - EPC: {epc} | TID: {tid}");

        if (ShouldEncodeTag(tid))
        {
            InitiateWriteOperation(reader, tid);
        }
    }

    private static bool ShouldEncodeTag(string tid)
    {
        if (!TagsToEncode.TryGetValue(tid, out TagEncodeInfo? tagInfo))
        {
            return false;
        }

        return !tagInfo.Encoded;
    }

    private static void InitiateWriteOperation(ImpinjReader reader, string tid)
    {
        TagEncodeInfo tagInfo = TagsToEncode[tid];

        Console.WriteLine($"Iniciando gravação: {tagInfo.CurrentEpc} -> {tagInfo.NewEpc}");

        TagOpSequence writeSequence = CreateWriteSequence(tagInfo);
        reader.AddOpSequence(writeSequence);
    }

    private static TagOpSequence CreateWriteSequence(TagEncodeInfo tagInfo)
    {
        TagOpSequence sequence = new TagOpSequence();

        ConfigureTargetTag(sequence, tagInfo.Tid);
        AddWriteOperation(sequence, tagInfo.NewEpc);

        return sequence;
    }

    private static void ConfigureTargetTag(TagOpSequence sequence, string tid)
    {
        sequence.TargetTag.MemoryBank = MemoryBank.Tid;
        sequence.TargetTag.BitPointer = 0;
        sequence.TargetTag.Data = tid;
    }

    private static void AddWriteOperation(TagOpSequence sequence, string newEpc)
    {
        TagWriteOp writeOperation = new TagWriteOp
        {
            Id = WriteOperationId,
            MemoryBank = MemoryBank.Epc,
            Data = TagData.FromHexString(newEpc),
            WordPointer = WordPointers.Epc
        };

        sequence.Ops.Add(writeOperation);
    }

    private static void OnTagOperationComplete(ImpinjReader reader, TagOpReport results)
    {
        foreach (TagOpResult result in results)
        {
            ProcessWriteResult(result);
        }
    }

    private static void ProcessWriteResult(TagOpResult result)
    {
        if (result is not TagWriteOpResult writeResult)
        {
            return;
        }

        if (writeResult.OpId != WriteOperationId)
        {
            return;
        }

        string tid = writeResult.Tag.Tid.ToHexString();
        UpdateTagEncodeStatus(tid, writeResult.Result);
    }

    private static void UpdateTagEncodeStatus(string tid, WriteResultStatus result)
    {
        if (!TagsToEncode.TryGetValue(tid, out TagEncodeInfo? tagInfo))
        {
            return;
        }

        if (tagInfo.Encoded)
        {
            return;
        }

        if (result == WriteResultStatus.Success)
        {
            tagInfo.Encoded = true;
            Console.WriteLine($"Gravação OK: {tid}");
        }
        else
        {
            Console.WriteLine($"Gravação falhou: {tid} - {result}");
        }
    }

    private static void StartWriteProcess(ImpinjReader reader)
    {
        Console.WriteLine("Coloque as tags na antena do leitor...");

        OperationStartTime = DateTime.Now;
        reader.Start();
    }

    private static void WaitForWriteCompletion()
    {
        while (HasPendingTags() && !IsOperationTimedOut())
        {
            Thread.Sleep(500);
        }
    }

    private static bool HasPendingTags()
    {
        int pendingCount = TagsToEncode.Values.Count(tag => !tag.Encoded);
        return pendingCount > 0;
    }

    private static bool IsOperationTimedOut()
    {
        DateTime timeoutTime = OperationStartTime.AddSeconds(TimeoutSeconds);
        return DateTime.Now > timeoutTime;
    }

    private static void StopAndDisconnect(ImpinjReader reader)
    {
        reader.Stop();
        reader.Disconnect();
    }

    private static void PrintWriteResults()
    {
        Console.WriteLine("\n=== RESULTADO ===");

        int encodedCount = TagsToEncode.Values.Count(tag => tag.Encoded);
        int failedCount = TagsToEncode.Values.Count(tag => !tag.Encoded);

        Console.WriteLine($"Gravados: {encodedCount} | Falhas: {failedCount}");

        foreach (KeyValuePair<string, TagEncodeInfo> entry in TagsToEncode)
        {
            PrintTagResult(entry.Key, entry.Value);
        }
    }

    private static void PrintTagResult(string tid, TagEncodeInfo tagInfo)
    {
        string status = tagInfo.Encoded ? "OK" : "FALHOU";
        Console.WriteLine($"[{status}] TID: {tid} | {tagInfo.CurrentEpc} -> {tagInfo.NewEpc}");
    }
}

using System.Collections.Concurrent;
using Impinj.OctaneSdk;

namespace WriteTagData;

/// <summary>
/// Pede a gravação quando a tag certa aparece e anota a resposta do leitor.
/// </summary>
internal sealed class TagEncoder(IReadOnlyDictionary<string, TagEncodeInfo> tags)
{
    private readonly ConcurrentDictionary<uint, TagEncodeInfo> _requests = new();
    private readonly ManualResetEventSlim _finished = new();
    private readonly Lock _gate = new();

    public void OnTagsReported(ImpinjReader reader, TagReport report)
    {
        foreach (Tag tag in report)
        {
            if (Claim(tag) is not { } target)
            {
                continue;
            }

            Console.WriteLine($"Gravando {target.CurrentEpc} -> {target.NewEpc}");
            TagOpSequence sequence = CreateSequence(target);
            _requests[sequence.Id] = target;

            try
            {
                reader.AddOpSequence(sequence);
            }
            catch (OctaneSdkException exception)
            {
                Fail(target, exception.Message);
            }
        }
    }

    public void OnTagOpComplete(ImpinjReader reader, TagOpReport report)
    {
        foreach (TagOpResult result in report)
        {
            if (result is not TagWriteOpResult write || !_requests.TryRemove(write.SequenceId, out TagEncodeInfo? target))
            {
                continue;
            }

            if (write.Result == WriteResultStatus.Success)
            {
                Succeed(target);
            }
            else
            {
                Fail(target, $"o leitor respondeu {write.Result}");
            }
        }
    }

    public void WaitForCompletion(TimeSpan limit)
    {
        _finished.Wait(limit);
    }

    /// <summary>Reserva a tag para gravar, se ela estiver no arquivo e com o EPC que o arquivo diz.</summary>
    private TagEncodeInfo? Claim(Tag tag)
    {
        if (!tag.IsFastIdPresent || !tags.TryGetValue(tag.Tid.ToHexString(), out TagEncodeInfo? target))
        {
            return null;
        }

        string epc = tag.Epc.ToHexString();

        lock (_gate)
        {
            if (target.Encoded || target.Requested)
            {
                return null;
            }

            if (epc == target.NewEpc)
            {
                Succeed(target);
                return null;
            }

            if (epc != target.CurrentEpc)
            {
                target.Problem = $"o EPC atual é {epc}, e não o do arquivo";
                return null;
            }

            target.Requested = true;
            target.Problem = "o leitor não respondeu a tempo";
            return target;
        }
    }

    private void Succeed(TagEncodeInfo target)
    {
        lock (_gate)
        {
            target.Encoded = true;

            if (tags.Values.All(tag => tag.Encoded))
            {
                _finished.Set();
            }
        }
    }

    /// <summary>A próxima leitura da tag pede de novo, até o prazo acabar.</summary>
    private void Fail(TagEncodeInfo target, string problem)
    {
        lock (_gate)
        {
            target.Requested = false;
            target.Problem = problem;
        }
    }

    private static TagOpSequence CreateSequence(TagEncodeInfo target)
    {
        TagOpSequence sequence = new();

        // Pelo TID, que não muda e é único: só esta tag aceita a gravação.
        sequence.TargetTag.MemoryBank = MemoryBank.Tid;
        sequence.TargetTag.BitPointer = 0;
        sequence.TargetTag.Data = target.Tid;

        sequence.Ops.Add(new TagWriteOp
        {
            MemoryBank = MemoryBank.Epc,
            Data = TagData.FromHexString(target.NewEpc),
            WordPointer = WordPointers.Epc
        });

        return sequence;
    }
}

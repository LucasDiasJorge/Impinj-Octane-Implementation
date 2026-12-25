using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rfid.Platform.Core;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <param name="Path">Arquivo de onde veio; nulo se ainda estava só em memória.</param>
internal sealed record OutboxPage(IReadOnlyList<EdgeBatch> Batches, string? Path);

/// <summary>
/// Fila de saída. Com a rede boa, vive em memória. Quando os trechos se acumulam, vão para o disco
/// em arquivos compactados do tamanho de um envio, para poupar a memória flash do leitor.
/// </summary>
internal sealed class Outbox
{
    private const string Extension = ".json.gz";

    /// <summary>Se nem o disco aceitar, quanto guardar em memória antes de perder o mais antigo.</summary>
    private const int MaxUnsaved = EdgeProtocol.MaxBatches * 10;

    private readonly string _directory;
    private readonly ILogger<Outbox> _logger;
    private readonly Lock _gate = new();
    private readonly LinkedList<Segment> _segments = [];
    private readonly List<EdgeBatch> _batches = [];
    private readonly SemaphoreSlim _signal = new(0, 1);
    private long _nextSegment = 1;
    private long _lostReads;

    public Outbox(string directory, ILogger<Outbox> logger)
    {
        _directory = directory;
        _logger = logger;
        CreateDirectory(directory);
        FindSegments();
    }

    /// <summary>Teto do disco. Acima dele saem os trechos mais antigos.</summary>
    public long MaxBytes { get; set; } = 64L << 20;

    public long LostReads => Interlocked.Read(ref _lostReads);

    public (long Bytes, DateTimeOffset? Since) Stored
    {
        get
        {
            lock (_gate)
            {
                return (_segments.Sum(segment => segment.Bytes), _segments.First?.Value.Since);
            }
        }
    }

    public void Add(EdgeBatch batch)
    {
        lock (_gate)
        {
            if (_batches.Count > 0 && ExtendSilence(_batches[^1], batch) is { } extended)
            {
                _batches[^1] = extended;
            }
            else
            {
                if (_batches.Count >= EdgeProtocol.MaxBatches
                    || _batches.Sum(waiting => waiting.Reads.Count) + batch.Reads.Count > EdgeProtocol.MaxReads)
                {
                    SaveLocked();
                }

                _batches.Add(batch);
            }

            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
    }

    /// <summary>Espera aparecer algo para enviar, por no máximo este tempo.</summary>
    public Task WaitAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        return _signal.WaitAsync(limit, cancellationToken);
    }

    /// <summary>O envio mais antigo que ainda não foi confirmado.</summary>
    public OutboxPage? Peek()
    {
        lock (_gate)
        {
            while (_segments.First is { } first)
            {
                try
                {
                    return new OutboxPage(Load(first.Value.Path), first.Value.Path);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException)
                {
                    _logger.LogError(exception, "Trecho guardado em {Path} está ilegível e foi descartado.", first.Value.Path);
                    Remove(first.Value, lost: true);
                }
            }

            return _batches.Count == 0 ? null : new OutboxPage(_batches.ToList(), null);
        }
    }

    /// <summary>A central recebeu.</summary>
    public void Confirm(OutboxPage page)
    {
        lock (_gate)
        {
            Remove(page, lost: false);
        }
    }

    /// <summary>A central recusou o conteúdo: insistir travaria a fila para sempre.</summary>
    public void Discard(OutboxPage page)
    {
        lock (_gate)
        {
            Remove(page, lost: true);
        }
    }

    /// <summary>Passa para o disco o que está em memória, para sobreviver a um desligamento.</summary>
    public void Save()
    {
        lock (_gate)
        {
            SaveLocked();
        }
    }

    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Horas de silêncio cabem em um trecho só.</summary>
    private static EdgeBatch? ExtendSilence(EdgeBatch last, EdgeBatch next)
    {
        bool continues = last.Reads.Count == 0 && next.Reads.Count == 0
            && last.Until == next.From && last.Session == next.Session
            && last.Online == next.Online && last.Error == next.Error;

        // Id novo: o anterior pode estar a caminho da central neste momento.
        return continues ? next with { From = last.From } : null;
    }

    private void SaveLocked()
    {
        if (_batches.Count == 0)
        {
            return;
        }

        int reads = _batches.Sum(CountReads);
        string name = string.Create(CultureInfo.InvariantCulture,
            $"{_nextSegment:D10}_{_batches[0].From.ToUnixTimeMilliseconds()}_{reads}{Extension}");
        string path = Path.Combine(_directory, name);
        string temporary = $"{path}.tmp";

        try
        {
            using (FileStream file = new(temporary, FileMode.Create, FileAccess.Write))
            {
                using (GZipStream gzip = new(file, CompressionLevel.Fastest, leaveOpen: true))
                {
                    JsonSerializer.Serialize(gzip, _batches, PlatformJson.Options);
                }

                file.Flush(flushToDisk: true);
            }

            // Só depois de completo ele ganha o nome definitivo: uma queda de energia não deixa meio arquivo.
            File.Move(temporary, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "Não foi possível guardar {Count} trechos em disco.", _batches.Count);

            if (_batches.Count >= MaxUnsaved)
            {
                _lostReads += _batches.Take(EdgeProtocol.MaxBatches).Sum(CountReads);
                _batches.RemoveRange(0, EdgeProtocol.MaxBatches);
            }

            return;
        }

        _segments.AddLast(new Segment(path, new FileInfo(path).Length, _batches[0].From, reads));
        _nextSegment++;
        _batches.Clear();
        DropExcess();
    }

    private void DropExcess()
    {
        while (_segments.Count > 1 && _segments.Sum(segment => segment.Bytes) > MaxBytes)
        {
            Segment oldest = _segments.First!.Value;
            _logger.LogWarning("Espaço para leituras guardadas acabou: {Count} leituras de {Since} foram descartadas.",
                oldest.Reads, oldest.Since);
            Remove(oldest, lost: true);
        }
    }

    private void Remove(OutboxPage page, bool lost)
    {
        if (page.Path is null)
        {
            HashSet<string> sent = page.Batches.Select(batch => batch.Id).ToHashSet(StringComparer.Ordinal);
            _batches.RemoveAll(batch => sent.Contains(batch.Id));
            _lostReads += lost ? page.Batches.Sum(CountReads) : 0;
        }
        else if (_segments.FirstOrDefault(segment => segment.Path == page.Path) is { } segment)
        {
            Remove(segment, lost);
        }
    }

    private void Remove(Segment segment, bool lost)
    {
        _segments.Remove(segment);
        _lostReads += lost ? segment.Reads : 0;

        try
        {
            File.Delete(segment.Path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Volta para a fila na próxima partida; a central reconhece o que já recebeu nesta.
            _logger.LogWarning(exception, "Não foi possível apagar {Path}.", segment.Path);
        }
    }

    private static int CountReads(EdgeBatch batch)
    {
        return batch.Reads.Sum(read => read.Count);
    }

    private static List<EdgeBatch> Load(string path)
    {
        using FileStream file = File.OpenRead(path);
        using GZipStream gzip = new(file, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<List<EdgeBatch>>(gzip, PlatformJson.Options)
            ?? throw new InvalidDataException("arquivo vazio");
    }

    /// <summary>Retoma o que uma execução anterior deixou. O nome traz tudo, sem precisar abrir.</summary>
    private void FindSegments()
    {
        foreach (string leftover in Directory.EnumerateFiles(_directory, "*.tmp"))
        {
            File.Delete(leftover);
        }

        foreach (string path in Directory.EnumerateFiles(_directory, $"*{Extension}").Order(StringComparer.Ordinal))
        {
            string[] parts = Path.GetFileName(path)[..^Extension.Length].Split('_');

            if (parts.Length == 3
                && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long number)
                && long.TryParse(parts[1], CultureInfo.InvariantCulture, out long since)
                && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int reads))
            {
                _segments.AddLast(new Segment(
                    path, new FileInfo(path).Length, DateTimeOffset.FromUnixTimeMilliseconds(since), reads));
                _nextSegment = number + 1;
            }
        }
    }

    private sealed record Segment(string Path, long Bytes, DateTimeOffset Since, int Reads);
}

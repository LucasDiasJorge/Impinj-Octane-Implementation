using Impinj.OctaneSdk;

namespace Impinj.Helpers;

/// <summary>
/// Wrapper para ImpinjReader com gerenciamento de ciclo de vida.
/// Implementa IDisposable para garantir desconexão adequada.
/// </summary>
public sealed class ReaderSession : IDisposable
{
    private readonly ImpinjReader _reader;
    private bool _disposed;
    private bool _started;

    public ImpinjReader Reader => _reader;
    public bool IsConnected => _reader.IsConnected;

    public ReaderSession()
    {
        _reader = new ImpinjReader();
    }

    public ReaderSession Connect(string hostname)
    {
        ThrowIfDisposed();

        Console.WriteLine($"[ReaderSession] Conectando em {hostname}...");
        _reader.Connect(hostname);
        Console.WriteLine("[ReaderSession] Conectado.");

        return this;
    }

    public ReaderSession Configure(Action<Settings> configureAction)
    {
        ThrowIfDisposed();
        ThrowIfNotConnected();

        Settings settings = _reader.QueryDefaultSettings();
        configureAction(settings);
        _reader.ApplySettings(settings);

        return this;
    }

    public ReaderSession OnTagsReported(Action<ImpinjReader, TagReport> handler)
    {
        _reader.TagsReported += (sender, report) => handler(sender, report);
        return this;
    }

    public ReaderSession OnGpiChanged(Action<ImpinjReader, GpiEvent> handler)
    {
        _reader.GpiChanged += (sender, gpiEvent) => handler(sender, gpiEvent);
        return this;
    }

    public ReaderSession Start()
    {
        ThrowIfDisposed();

        Console.WriteLine("[ReaderSession] Iniciando leitura...");
        _reader.Start();
        _started = true;

        return this;
    }

    public ReaderSession Stop()
    {
        if (_started)
        {
            Console.WriteLine("[ReaderSession] Parando leitura...");
            _reader.Stop();
            _started = false;
        }

        return this;
    }

    public void WaitForEnter(string message = "Pressione ENTER para parar...")
    {
        Console.WriteLine(message);
        Console.ReadLine();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Stop();

        if (_reader.IsConnected)
        {
            Console.WriteLine("[ReaderSession] Desconectando...");
            _reader.Disconnect();
        }

        _disposed = true;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ReaderSession));
        }
    }

    private void ThrowIfNotConnected()
    {
        if (!_reader.IsConnected)
        {
            throw new InvalidOperationException("Conecte antes de configurar.");
        }
    }
}


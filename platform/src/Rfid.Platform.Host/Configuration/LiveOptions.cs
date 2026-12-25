namespace Rfid.Platform.Host.Configuration;

/// <summary>
/// Configuração em vigor: a do arquivo, com as seções alteradas pelo painel por cima.
/// Quem precisa de uma opção lê <see cref="Current"/> na hora do uso, e não na construção.
/// </summary>
public sealed class LiveOptions
{
    private volatile PlatformOptions _current;

    public LiveOptions(PlatformOptions file, PlatformOptions? current = null)
    {
        File = file;
        _current = current ?? file;
    }

    /// <summary>O que veio de appsettings e variáveis de ambiente.</summary>
    public PlatformOptions File { get; }

    public PlatformOptions Current => _current;

    internal void Replace(PlatformOptions options)
    {
        _current = options;
    }
}

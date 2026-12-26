using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rfid.Platform.Core;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <summary>Configuração que estava em teste, ou que já foi recusada se houver motivo.</summary>
internal sealed record ConfigNote(string Revision, string? Rejection = null);

/// <summary>
/// Última configuração que funcionou, para o leitor voltar a trabalhar mesmo que ligue sem rede.
/// Ao lado, uma anotação sobre a que está em teste: se o programa cair com ela, a próxima partida sabe.
/// </summary>
internal sealed class ConfigFile
{
    private readonly string _path;
    private readonly string _notePath;
    private readonly ILogger<ConfigFile> _logger;
    private volatile string? _error;

    public ConfigFile(string directory, ILogger<ConfigFile> logger)
    {
        _path = Path.Combine(directory, "config.json");
        _notePath = Path.Combine(directory, "config-em-teste.json");
        _logger = logger;
    }

    /// <summary>Por que a configuração em uso não está no disco; nulo se está.</summary>
    public string? Error => _error;

    public EdgeConfig? Load()
    {
        return Load<EdgeConfig>(_path);
    }

    public void Save(EdgeConfig config)
    {
        _error = Save(_path, config);
    }

    public ConfigNote? LoadNote()
    {
        return Load<ConfigNote>(_notePath);
    }

    public void SaveNote(ConfigNote note)
    {
        Save(_notePath, note);
    }

    public void ClearNote()
    {
        SafeFile.TryDelete(_notePath);
    }

    private T? Load<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? PlatformJson.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "{Path} está ilegível; seguindo sem ele.", path);
            return null;
        }
    }

    /// <returns>O que impediu; nulo se gravou.</returns>
    private string? Save<T>(string path, T value)
    {
        try
        {
            SafeFile.Write(path, PlatformJson.Serialize(value));
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "Não foi possível gravar {Path}. O que ele diria vale até o próximo reinício.", path);
            return exception.Message;
        }
    }
}

using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rfid.Platform.Core;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <summary>Última configuração recebida, para o leitor voltar a trabalhar mesmo que ligue sem rede.</summary>
internal sealed class ConfigFile
{
    private readonly string _path;
    private readonly ILogger<ConfigFile> _logger;

    public ConfigFile(string directory, ILogger<ConfigFile> logger)
    {
        _path = Path.Combine(directory, "config.json");
        _logger = logger;
    }

    public EdgeConfig? Load()
    {
        try
        {
            return File.Exists(_path) ? PlatformJson.Deserialize<EdgeConfig>(File.ReadAllText(_path)) : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "Configuração guardada em {Path} está ilegível; esperando a da central.", _path);
            return null;
        }
    }

    public void Save(EdgeConfig config)
    {
        try
        {
            File.WriteAllText($"{_path}.tmp", PlatformJson.Serialize(config));
            File.Move($"{_path}.tmp", _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "Não foi possível guardar a configuração. Ela vale até o próximo reinício.");
        }
    }
}

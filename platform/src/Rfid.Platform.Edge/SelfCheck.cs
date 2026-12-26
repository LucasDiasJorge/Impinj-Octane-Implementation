using System.Security.Cryptography;
using Rfid.Platform.Core;
using Rfid.Platform.Readers;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <summary>
/// Uma versão recém-baixada é ligada uma vez só para isto: provar que abre neste aparelho, que o SDK
/// carrega e que ela entende a configuração em uso. Não toca no leitor nem na rede.
/// </summary>
internal static class SelfCheck
{
    /// <summary>Quem confere informa aqui a pasta de dados do edge em uso.</summary>
    public const string Variable = "RFID_EDGE_CHECK";

    public static string? DataPath => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path ? path : null;

    public static int Run(string dataPath)
    {
        string config = Path.Combine(dataPath, "config.json");

        if (File.Exists(config))
        {
            PlatformJson.Deserialize<EdgeConfig>(File.ReadAllText(config));
        }

        ReaderLoop.CheckDependencies();

        // Uma versão nova do .NET pode não aceitar o OpenSSL do aparelho, e aí o processo aborta aqui.
        SHA256.HashData([]);
        Console.WriteLine(CentralClient.Version);
        return 0;
    }
}

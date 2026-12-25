using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Rfid.Platform.Host.Storage;
using Rfid.Platform.Readers.Edge;
using static Rfid.Platform.Host.Storage.SqliteDatabase;

namespace Rfid.Platform.Host.Edges;

/// <param name="Hint">Final da chave, para reconhecer qual está no leitor.</param>
public sealed record EdgeKeyInfo(string ReaderId, string Hint, DateTimeOffset CreatedAt);

/// <summary>
/// Uma chave por leitor remoto. Ela diz qual leitor é aquele, e só serve para enviar as leituras dele:
/// não abre a API nem o painel. No banco fica só o resumo criptográfico, então perdeu, gera outra.
/// </summary>
public sealed class EdgeKeys
{
    private const int KeyBytes = 32;
    private const int HintLength = 4;

    private readonly SqliteDatabase _database;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private volatile IReadOnlyDictionary<string, EdgeKeyInfo> _byHash;

    public EdgeKeys(SqliteDatabase database, TimeProvider time)
    {
        _database = database;
        _time = time;
        _byHash = Load();
    }

    /// <summary>Cria a chave do leitor. A anterior, se havia, deixa de valer na hora.</summary>
    public string Issue(string readerId)
    {
        string key = EdgeProtocol.KeyPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(KeyBytes));

        Change(() => _database.Execute(
            """
            INSERT INTO edge_keys (reader, hash, hint, created_at) VALUES ($reader, $hash, $hint, $createdAt)
            ON CONFLICT (reader) DO UPDATE SET
              reader = excluded.reader, hash = excluded.hash, hint = excluded.hint, created_at = excluded.created_at
            """,
            command =>
            {
                Bind(command, "$reader", readerId);
                Bind(command, "$hash", Hash(key));
                Bind(command, "$hint", key[^HintLength..]);
                Bind(command, "$createdAt", _time.GetUtcNow().ToUnixTimeMilliseconds());
            }));

        return key;
    }

    public bool Revoke(string readerId)
    {
        return Change(() => _database.Execute(
            "DELETE FROM edge_keys WHERE reader = $reader", command => Bind(command, "$reader", readerId))) > 0;
    }

    /// <summary>De quem é esta chave; nulo se não vale.</summary>
    public string? FindReader(string? key)
    {
        return string.IsNullOrEmpty(key) ? null : _byHash.GetValueOrDefault(Hash(key))?.ReaderId;
    }

    public EdgeKeyInfo? Find(string readerId)
    {
        return _byHash.Values.FirstOrDefault(info => info.ReaderId.Equals(readerId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Apaga as chaves de leitores que saíram do cadastro.</summary>
    public void KeepOnly(IReadOnlyCollection<string> readerIds)
    {
        foreach (EdgeKeyInfo info in _byHash.Values
            .Where(info => !readerIds.Contains(info.ReaderId, StringComparer.OrdinalIgnoreCase))
            .ToList())
        {
            Revoke(info.ReaderId);
        }
    }

    private int Change(Func<int> change)
    {
        lock (_gate)
        {
            int changed = change();
            _byHash = Load();
            return changed;
        }
    }

    private Dictionary<string, EdgeKeyInfo> Load()
    {
        return _database.Read(
            "SELECT hash, reader, hint, created_at FROM edge_keys",
            null,
            reader => (Hash: reader.GetString(0), Info: new EdgeKeyInfo(
                reader.GetString(1), reader.GetString(2), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)))))
            .ToDictionary(row => row.Hash, row => row.Info, StringComparer.Ordinal);
    }

    /// <summary>A chave tem 256 bits de acaso: não há o que adivinhar, e um resumo simples basta.</summary>
    private static string Hash(string key)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }
}

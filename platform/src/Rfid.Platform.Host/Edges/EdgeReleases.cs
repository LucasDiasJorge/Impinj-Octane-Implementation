using Rfid.Platform.Host.Storage;
using Rfid.Platform.Readers.Edge;
using static Rfid.Platform.Host.Storage.SqliteDatabase;

namespace Rfid.Platform.Host.Edges;

/// <summary>Uma versão do edge guardada na central, para um tipo de aparelho.</summary>
public sealed record EdgeRelease(
    string Version, string Runtime, string Sha256, long Bytes, long UnpackedBytes, DateTimeOffset CreatedAt);

/// <summary>Pacotes do edge que a central pode instalar nos leitores. Ficam em arquivos ao lado do banco.</summary>
public sealed class EdgeReleases
{
    private readonly SqliteDatabase _database;
    private readonly TimeProvider _time;
    private readonly string _directory;
    private readonly Lock _gate = new();
    private volatile IReadOnlyList<EdgeRelease> _releases;

    public EdgeReleases(SqliteDatabase database, TimeProvider time)
    {
        _database = database;
        _time = time;
        _directory = Path.Combine(Path.GetDirectoryName(database.FilePath)!, "edge-versoes");
        _releases = Load();
    }

    /// <summary>Da mais nova para a mais antiga.</summary>
    public IReadOnlyList<EdgeRelease> List()
    {
        return _releases;
    }

    public EdgeRelease? Find(string version, string runtime)
    {
        return _releases.FirstOrDefault(release => release.Runtime == runtime
            && release.Version.Equals(version, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>O arquivo do pacote; nulo se a central não tem.</summary>
    public string? FindFile(string sha256)
    {
        return _releases.Any(release => release.Sha256 == sha256) && File.Exists(PathOf(sha256)) ? PathOf(sha256) : null;
    }

    /// <summary>Recebe um pacote. Enviar o mesmo arquivo de novo não muda nada.</summary>
    /// <exception cref="InvalidDataException">O conteúdo não serve, com o motivo na mensagem.</exception>
    public async Task<EdgeRelease> AddAsync(Stream content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        string temporary = Path.Combine(_directory, $"{Guid.NewGuid():N}.tmp");

        try
        {
            string hash;
            long bytes;
            EdgeManifest manifest;
            long unpacked;

            await using (FileStream file = new(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                await content.CopyToAsync(file, cancellationToken);
                await file.FlushAsync(cancellationToken);
                file.Position = 0;
                (manifest, unpacked) = EdgePackage.Inspect(file);
                file.Position = 0;
                hash = await EdgePackage.HashAsync(file, cancellationToken);
                bytes = file.Length;
            }

            return Register(new EdgeRelease(manifest.Version, manifest.Runtime, hash, bytes, unpacked, _time.GetUtcNow()), temporary);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public bool Remove(string version, string runtime)
    {
        lock (_gate)
        {
            if (Find(version, runtime) is not { } release)
            {
                return false;
            }

            _database.Execute("DELETE FROM edge_releases WHERE sha256 = $sha256", command => Bind(command, "$sha256", release.Sha256));
            _releases = Load();
            File.Delete(PathOf(release.Sha256));
            return true;
        }
    }

    private EdgeRelease Register(EdgeRelease release, string temporary)
    {
        lock (_gate)
        {
            if (Find(release.Version, release.Runtime) is { } existing)
            {
                // Um número de versão que muda de conteúdo deixaria sem saber o que roda em cada leitor.
                return existing.Sha256 == release.Sha256
                    ? existing
                    : throw new InvalidDataException(
                        $"já existe outro pacote da versão {release.Version} para {release.Runtime}; publique com um número novo");
            }

            File.Move(temporary, PathOf(release.Sha256), overwrite: true);
            _database.Execute(
                """
                INSERT INTO edge_releases (sha256, version, runtime, bytes, unpacked_bytes, created_at)
                VALUES ($sha256, $version, $runtime, $bytes, $unpacked, $createdAt)
                """,
                command =>
                {
                    Bind(command, "$sha256", release.Sha256);
                    Bind(command, "$version", release.Version);
                    Bind(command, "$runtime", release.Runtime);
                    Bind(command, "$bytes", release.Bytes);
                    Bind(command, "$unpacked", release.UnpackedBytes);
                    Bind(command, "$createdAt", release.CreatedAt.ToUnixTimeMilliseconds());
                });
            _releases = Load();
            return release;
        }
    }

    private string PathOf(string sha256)
    {
        return Path.Combine(_directory, $"{sha256}.zip");
    }

    private List<EdgeRelease> Load()
    {
        return _database.Read(
            "SELECT version, runtime, sha256, bytes, unpacked_bytes, created_at FROM edge_releases ORDER BY created_at DESC, runtime",
            null,
            reader => new EdgeRelease(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetInt64(4), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)))).ToList();
    }
}

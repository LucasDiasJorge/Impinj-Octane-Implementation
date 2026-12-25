using Rfid.Platform.Host.Storage;
using Rfid.Platform.Readers.Edge;
using static Rfid.Platform.Host.Storage.SqliteDatabase;

namespace Rfid.Platform.Host.Edges;

public enum EdgeUpdateState
{
    /// <summary>Espera a vez: um leitor por vez, e só enquanto a versão estiver dando certo.</summary>
    Queued,

    /// <summary>O edge está baixando e conferindo; o leitor continua lendo.</summary>
    Installing,

    /// <summary>Rodando, mas ainda sem provar que lê e fala com a central.</summary>
    Testing,

    Done,

    /// <summary>Não serviu, e o edge ficou com a versão anterior.</summary>
    Failed
}

/// <param name="WaitingFor">De qual leitor depende para começar.</param>
public sealed record EdgeUpdateView(string Version, EdgeUpdateState State, string? Error, DateTimeOffset ChangedAt, string? WaitingFor);

/// <summary>
/// Leva uma versão nova aos leitores sem arriscar todos de uma vez: o próximo só começa quando o
/// anterior confirma. Se em um deles a versão não servir, os que estão na fila esperam uma decisão.
/// </summary>
public sealed class EdgeUpdates
{
    private readonly SqliteDatabase _database;
    private readonly EdgeReleases _releases;
    private readonly TimeProvider _time;
    private readonly ILogger<EdgeUpdates> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Row> _rows;

    public EdgeUpdates(SqliteDatabase database, EdgeReleases releases, TimeProvider time, ILogger<EdgeUpdates> logger)
    {
        _database = database;
        _releases = releases;
        _time = time;
        _logger = logger;
        _rows = Load();
    }

    public EdgeUpdateView? Find(string readerId)
    {
        lock (_gate)
        {
            return _rows.GetValueOrDefault(readerId) is { } row
                ? new EdgeUpdateView(row.Version, row.State, row.Error, row.ChangedAt, row.State == EdgeUpdateState.Queued ? FindBlocker(row)?.ReaderId : null)
                : null;
        }
    }

    /// <summary>
    /// Pede a versão nestes leitores, ou insiste nela onde não tinha servido. Quem pede depois de uma
    /// falha já sabe dela, então só as próximas seguram a fila.
    /// </summary>
    public void Request(string version, IEnumerable<string> readerIds)
    {
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();

            foreach (string readerId in readerIds)
            {
                Row? previous = _rows.GetValueOrDefault(readerId);

                // Já em andamento com a mesma versão: pedir de novo recomeçaria à toa.
                if (previous?.Version == version && previous.State is EdgeUpdateState.Installing or EdgeUpdateState.Testing)
                {
                    continue;
                }

                // A hora serve de número: cresce mesmo que o pedido anterior tenha sido cancelado e esquecido.
                long attempt = Math.Max(now.ToUnixTimeMilliseconds(), (previous?.Attempt ?? 0) + 1);
                Save(new Row(readerId, version, attempt, EdgeUpdateState.Queued, null, now, now));
            }
        }
    }

    /// <summary>Esquece o pedido. Um download em andamento para no próximo contato; uma versão já instalada fica.</summary>
    public bool Cancel(string readerId)
    {
        lock (_gate)
        {
            return _rows.ContainsKey(readerId) && Delete(readerId);
        }
    }

    /// <summary>Leitores que ainda dependem deste pacote.</summary>
    public bool IsWanted(string version)
    {
        lock (_gate)
        {
            return _rows.Values.Any(row => row.Version == version
                && row.State is EdgeUpdateState.Queued or EdgeUpdateState.Installing or EdgeUpdateState.Testing);
        }
    }

    public void KeepOnly(IReadOnlyCollection<string> readerIds)
    {
        lock (_gate)
        {
            foreach (string gone in _rows.Keys.Where(id => !readerIds.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                Delete(gone);
            }
        }
    }

    /// <summary>A cada contato do edge: anota em que ponto ele está e devolve o que ele deve rodar.</summary>
    public EdgeUpdateOffer? Follow(string readerId, EdgePackageReport? package)
    {
        lock (_gate)
        {
            if (_rows.GetValueOrDefault(readerId) is not { } row)
            {
                return null;
            }

            if (package is null)
            {
                Move(row, EdgeUpdateState.Failed, "este edge é de antes da atualização à distância; instale a versão nova nele à mão, uma vez");
                return null;
            }

            if (_releases.Find(row.Version, package.Runtime) is not { } release)
            {
                if (row.State != EdgeUpdateState.Done)
                {
                    Move(row, EdgeUpdateState.Failed, $"não há pacote da versão {row.Version} para {package.Runtime}");
                }

                return null;
            }

            if (package.Sha256 == release.Sha256)
            {
                Move(row, package.OnTrial ? EdgeUpdateState.Testing : EdgeUpdateState.Done);
                return Offer(row, release);
            }

            if (package.Rejected is { } rejected && rejected.Sha256 == release.Sha256 && rejected.Attempt >= row.Attempt)
            {
                Move(row, EdgeUpdateState.Failed, rejected.Reason);
                return null;
            }

            switch (row.State)
            {
                case EdgeUpdateState.Failed:
                    return null;

                case EdgeUpdateState.Done:
                    // Alguém instalou outra coisa no aparelho. Quem esteve lá sabe mais do que este pedido antigo.
                    Delete(readerId);
                    return null;

                case EdgeUpdateState.Queued when FindBlocker(row) is not null:
                    return null;

                default:
                    Move(row, EdgeUpdateState.Installing);
                    return Offer(row, release);
            }
        }
    }

    private static EdgeUpdateOffer Offer(Row row, EdgeRelease release)
    {
        return new EdgeUpdateOffer
        {
            Version = release.Version,
            Sha256 = release.Sha256,
            Bytes = release.Bytes,
            UnpackedBytes = release.UnpackedBytes,
            Attempt = row.Attempt
        };
    }

    /// <summary>Quem está trocando de versão agora, ou onde esta mesma versão falhou depois do pedido.</summary>
    private Row? FindBlocker(Row row)
    {
        return _rows.Values
            .Where(other => other.ReaderId != row.ReaderId)
            .Where(other => other.State is EdgeUpdateState.Installing or EdgeUpdateState.Testing
                || (other.State == EdgeUpdateState.Failed && other.Version == row.Version && other.ChangedAt >= row.RequestedAt))
            .OrderBy(other => other.RequestedAt)
            .FirstOrDefault();
    }

    private void Move(Row row, EdgeUpdateState state, string? error = null)
    {
        if (row.State == state && row.Error == error)
        {
            return;
        }

        if (state == EdgeUpdateState.Failed)
        {
            _logger.LogWarning("A versão {Version} não ficou no edge de {Reader}: {Error}.", row.Version, row.ReaderId, error);
        }
        else
        {
            _logger.LogInformation("Versão {Version} no edge de {Reader}: {State}.", row.Version, row.ReaderId, state);
        }

        Save(row with { State = state, Error = error, ChangedAt = _time.GetUtcNow() });
    }

    private void Save(Row row)
    {
        _database.Execute(
            """
            INSERT INTO edge_updates (reader, version, attempt, state, error, requested_at, changed_at)
            VALUES ($reader, $version, $attempt, $state, $error, $requestedAt, $changedAt)
            ON CONFLICT (reader) DO UPDATE SET
              version = excluded.version, attempt = excluded.attempt, state = excluded.state, error = excluded.error,
              requested_at = excluded.requested_at, changed_at = excluded.changed_at
            """,
            command =>
            {
                Bind(command, "$reader", row.ReaderId);
                Bind(command, "$version", row.Version);
                Bind(command, "$attempt", row.Attempt);
                Bind(command, "$state", row.State.ToString());
                Bind(command, "$error", row.Error);
                Bind(command, "$requestedAt", row.RequestedAt.ToUnixTimeMilliseconds());
                Bind(command, "$changedAt", row.ChangedAt.ToUnixTimeMilliseconds());
            });
        _rows[row.ReaderId] = row;
    }

    private bool Delete(string readerId)
    {
        _database.Execute("DELETE FROM edge_updates WHERE reader = $reader", command => Bind(command, "$reader", readerId));
        return _rows.Remove(readerId);
    }

    private Dictionary<string, Row> Load()
    {
        return _database.Read(
            "SELECT reader, version, attempt, state, error, requested_at, changed_at FROM edge_updates",
            null,
            reader => new Row(reader.GetString(0), reader.GetString(1), reader.GetInt64(2),
                Enum.Parse<EdgeUpdateState>(reader.GetString(3)), reader.IsDBNull(4) ? null : reader.GetString(4),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6))))
            .ToDictionary(row => row.ReaderId, StringComparer.OrdinalIgnoreCase);
    }

    /// <param name="Attempt">Cresce a cada pedido: é o que deixa insistir em uma versão recusada.</param>
    private sealed record Row(
        string ReaderId, string Version, long Attempt, EdgeUpdateState State, string? Error, DateTimeOffset RequestedAt, DateTimeOffset ChangedAt);
}

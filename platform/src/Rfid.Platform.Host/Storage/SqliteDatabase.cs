using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Rfid.Platform.Host.Configuration;

namespace Rfid.Platform.Host.Storage;

/// <summary>Acesso ao arquivo SQLite, compartilhado por eventos, configurações e relatórios.</summary>
public sealed class SqliteDatabase
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _connectionString;

    /// <summary>O SQLite aceita um escritor por vez; o lock evita esperar pelo busy timeout.</summary>
    private readonly Lock _writeGate = new();

    public SqliteDatabase(IOptions<PlatformOptions> options, IHostEnvironment environment)
    {
        FilePath = Path.GetFullPath(options.Value.Storage.Path, environment.ContentRootPath);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        RestrictAccess();

        _connectionString = new SqliteConnectionStringBuilder { DataSource = FilePath }.ToString();
        CreateSchema();
    }

    public string FilePath { get; }

    /// <summary>Espaço em disco, somando o log de escrita que ainda não foi incorporado.</summary>
    public long SizeInBytes => new[] { FilePath, $"{FilePath}-wal" }
        .Select(path => new FileInfo(path))
        .Sum(file => file.Exists ? file.Length : 0);

    public int Execute(string sql, Action<SqliteCommand>? bind = null)
    {
        lock (_writeGate)
        {
            using SqliteConnection connection = Open();
            using SqliteCommand command = Command(connection, null, sql);
            bind?.Invoke(command);
            return command.ExecuteNonQuery();
        }
    }

    public void Write(Action<SqliteConnection, SqliteTransaction> work)
    {
        lock (_writeGate)
        {
            using SqliteConnection connection = Open();
            using SqliteTransaction transaction = connection.BeginTransaction();
            work(connection, transaction);
            transaction.Commit();
        }
    }

    public List<T> Read<T>(string sql, Action<SqliteCommand>? bind, Func<SqliteDataReader, T> map)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, null, sql);
        bind?.Invoke(command);

        using SqliteDataReader reader = command.ExecuteReader();
        List<T> rows = [];

        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    public static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    public static void Bind(SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    /// <summary>O banco pode guardar credenciais da API externa: só o dono do processo lê.</summary>
    private void RestrictAccess()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (!File.Exists(FilePath))
        {
            // O SQLite aceita um arquivo vazio, e os auxiliares (-wal, -shm) herdam a permissão dele.
            File.Open(FilePath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = OwnerOnly
            }).Dispose();
        }

        foreach (string file in new[] { FilePath, $"{FilePath}-wal", $"{FilePath}-shm" }.Where(File.Exists))
        {
            File.SetUnixFileMode(file, OwnerOnly);
        }
    }

    private void CreateSchema()
    {
        Execute(
            """
            PRAGMA journal_mode = WAL;

            CREATE TABLE IF NOT EXISTS events (
              seq INTEGER PRIMARY KEY AUTOINCREMENT,
              id TEXT NOT NULL,
              type TEXT NOT NULL,
              occurred_at INTEGER NOT NULL,
              epc TEXT,
              zone TEXT,
              dwell REAL,
              dwell_zone TEXT,
              flow TEXT,
              payload TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_events_time ON events (occurred_at, type);
            CREATE INDEX IF NOT EXISTS ix_events_epc ON events (epc, seq) WHERE epc IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_events_reader ON events (occurred_at)
              WHERE type IN ('reader.online', 'reader.offline');

            CREATE TABLE IF NOT EXISTS outbox (
              seq INTEGER PRIMARY KEY,
              rejected INTEGER NOT NULL DEFAULT 0,
              error TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_outbox_rejected ON outbox (rejected, seq);

            CREATE TABLE IF NOT EXISTS rules (id TEXT PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS insights (id TEXT PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);

            CREATE TABLE IF NOT EXISTS settings (
              section TEXT PRIMARY KEY,
              payload TEXT NOT NULL,
              updated_at INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS edge_keys (
              reader TEXT PRIMARY KEY COLLATE NOCASE,
              hash TEXT NOT NULL UNIQUE,
              hint TEXT NOT NULL,
              created_at INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS edge_releases (
              sha256 TEXT PRIMARY KEY,
              version TEXT NOT NULL COLLATE NOCASE,
              runtime TEXT NOT NULL,
              bytes INTEGER NOT NULL,
              unpacked_bytes INTEGER NOT NULL,
              created_at INTEGER NOT NULL,
              UNIQUE (version, runtime)
            );

            CREATE TABLE IF NOT EXISTS edge_updates (
              reader TEXT PRIMARY KEY COLLATE NOCASE,
              version TEXT NOT NULL,
              attempt INTEGER NOT NULL,
              state TEXT NOT NULL,
              error TEXT,
              requested_at INTEGER NOT NULL,
              changed_at INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS read_hours (
              hour INTEGER NOT NULL,
              reader TEXT NOT NULL,
              antenna INTEGER NOT NULL,
              reads INTEGER NOT NULL,
              ignored INTEGER NOT NULL,
              ghosts INTEGER NOT NULL,
              sightings INTEGER NOT NULL,
              rssi_sum REAL NOT NULL,
              rssi_count INTEGER NOT NULL,
              PRIMARY KEY (hour, reader, antenna)
            ) WITHOUT ROWID;

            CREATE TABLE IF NOT EXISTS rule_hours (
              hour INTEGER NOT NULL,
              rule_id TEXT NOT NULL,
              reads INTEGER NOT NULL,
              PRIMARY KEY (hour, rule_id)
            ) WITHOUT ROWID;

            CREATE TABLE IF NOT EXISTS delivery_hours (
              hour INTEGER PRIMARY KEY,
              delivered INTEGER NOT NULL,
              requests INTEGER NOT NULL,
              failures INTEGER NOT NULL,
              rejected INTEGER NOT NULL,
              delay_sum REAL NOT NULL
            );
            """);
    }

    private SqliteConnection Open()
    {
        SqliteConnection connection = new(_connectionString);
        connection.Open();

        // Em WAL, NORMAL não corrompe o banco em queda de energia e poupa a memória flash do leitor.
        using SqliteCommand pragma = Command(connection, null, "PRAGMA synchronous = NORMAL");
        pragma.ExecuteNonQuery();
        return connection;
    }
}

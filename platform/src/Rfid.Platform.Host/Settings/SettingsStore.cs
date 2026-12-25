using Rfid.Platform.Host.Storage;
using static Rfid.Platform.Host.Storage.SqliteDatabase;

namespace Rfid.Platform.Host.Settings;

/// <summary>Uma seção alterada pelo painel.</summary>
public sealed record StoredSection(string Section, string Payload, DateTimeOffset UpdatedAt);

/// <summary>Seções de configuração salvas pelo painel. O que não está aqui vale como veio do arquivo.</summary>
public sealed class SettingsStore
{
    private readonly SqliteDatabase _database;

    public SettingsStore(SqliteDatabase database)
    {
        _database = database;
    }

    public IReadOnlyDictionary<string, StoredSection> Load()
    {
        return _database.Read(
            "SELECT section, payload, updated_at FROM settings",
            null,
            reader => new StoredSection(
                reader.GetString(0), reader.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))))
            .ToDictionary(stored => stored.Section, StringComparer.Ordinal);
    }

    public void Save(StoredSection stored)
    {
        _database.Execute(
            """
            INSERT INTO settings (section, payload, updated_at) VALUES ($section, $payload, $updatedAt)
            ON CONFLICT (section) DO UPDATE SET payload = excluded.payload, updated_at = excluded.updated_at
            """,
            command =>
            {
                Bind(command, "$section", stored.Section);
                Bind(command, "$payload", stored.Payload);
                Bind(command, "$updatedAt", stored.UpdatedAt.ToUnixTimeMilliseconds());
            });
    }

    public void Delete(string section)
    {
        _database.Execute("DELETE FROM settings WHERE section = $section", command => Bind(command, "$section", section));
    }
}

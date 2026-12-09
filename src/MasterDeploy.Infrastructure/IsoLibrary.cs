using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MasterDeploy.Infrastructure;

public sealed record IsoLibraryEntry(string Path, IsoInspection? LastInspection);

public sealed class IsoLibrary
{
    private readonly string connectionString;
    private const int SchemaVersion = 1;

    public IsoLibrary(string databasePath)
    {
        connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        var version = (long)command.ExecuteScalar()!;
        if (version > SchemaVersion)
            throw new InvalidDataException("Versão da biblioteca ISO incompatível com esta aplicação.");
        if (version == 0)
        {
            command.CommandText = """
                CREATE TABLE iso_image (
                    path_key TEXT PRIMARY KEY,
                    file_path TEXT NOT NULL,
                    bytes INTEGER,
                    sha256 TEXT,
                    file_system TEXT,
                    install_image TEXT,
                    structure_issue TEXT,
                    modified_ticks INTEGER,
                    checked_at TEXT
                ) STRICT;
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void DiscoverDocuments(string documentsPath)
    {
        if (string.IsNullOrWhiteSpace(documentsPath))
            return;

        foreach (var title in new[] { "Windows 10.iso", "Windows 11.iso" })
        {
            var path = Path.Combine(documentsPath, title);
            if (File.Exists(path))
                RegisterPath(IsoHash.IsoPath(path));
        }
    }

    public string Import(string filePath)
    {
        var path = IsoHash.IsoPath(filePath);
        if (!File.Exists(path))
            throw new FileNotFoundException("O arquivo ISO selecionado está indisponível.", path);

        RegisterPath(path);
        return path;
    }

    public IReadOnlyList<IsoLibraryEntry> ReadAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT file_path, bytes, sha256, file_system, install_image, structure_issue, modified_ticks, checked_at
            FROM iso_image ORDER BY file_path COLLATE NOCASE;
            """;
        using var reader = command.ExecuteReader();
        var entries = new List<IsoLibraryEntry>();
        while (reader.Read())
        {
            var inspection = reader.IsDBNull(7) ? null : new IsoInspection(
                reader.GetInt64(1), reader.GetString(2), OptionalText(reader, 3),
                OptionalText(reader, 4), OptionalText(reader, 5), reader.GetInt64(6),
                DateTimeOffset.ParseExact(reader.GetString(7), "O", CultureInfo.InvariantCulture));
            entries.Add(new IsoLibraryEntry(reader.GetString(0), inspection));
        }
        return entries;
    }

    public void SaveInspection(string filePath, IsoInspection inspection)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE iso_image
            SET bytes = $bytes, sha256 = $hash, file_system = $format, install_image = $install,
                structure_issue = $issue, modified_ticks = $modified, checked_at = $checked
            WHERE path_key = $key;
            """;
        command.Parameters.AddWithValue("$key", PathKey(IsoHash.IsoPath(filePath)));
        command.Parameters.AddWithValue("$bytes", inspection.Bytes);
        command.Parameters.AddWithValue("$hash", inspection.Sha256);
        command.Parameters.AddWithValue("$format", (object?)inspection.FileSystem ?? DBNull.Value);
        command.Parameters.AddWithValue("$install", (object?)inspection.InstallImage ?? DBNull.Value);
        command.Parameters.AddWithValue("$issue", (object?)inspection.StructureIssue ?? DBNull.Value);
        command.Parameters.AddWithValue("$modified", inspection.ModifiedUtcTicks);
        command.Parameters.AddWithValue("$checked", inspection.CheckedAt.ToString("O", CultureInfo.InvariantCulture));
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("A imagem verificada não está mais cadastrada na biblioteca.");
    }

    private void RegisterPath(string path)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO iso_image(path_key, file_path) VALUES($key, $path)
            ON CONFLICT(path_key) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$key", PathKey(path));
        command.Parameters.AddWithValue("$path", path);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString) { DefaultTimeout = 5 };
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string PathKey(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;

    private static string? OptionalText(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetString(column);
}

using System.Globalization;
using Microsoft.Data.Sqlite;
using UniversalSoftwareInstaller.Core.Models;
using UniversalSoftwareInstaller.Core.Persistence;

namespace UniversalSoftwareInstaller.Infrastructure.Persistence;

public sealed partial class SqliteWorkspaceStore(string databasePath) : IWorkspaceStore
{
    private static readonly string[] Migrations = ["001_initial.sql", "002_queue.sql"];
    private const string MigrationPrefix = "UniversalSoftwareInstaller.Infrastructure.Persistence.Migrations.";

    public WorkspaceSnapshot Load()
    {
        using var connection = Open();
        Migrate(connection);
        using var transaction = connection.BeginTransaction(deferred: true);

        var themeValue = Scalar(transaction, "SELECT value FROM preferences WHERE key = 'theme';");
        var theme = themeValue switch
        {
            "Light" => ThemePreference.Light,
            "Dark" => ThemePreference.Dark,
            _ => ThemePreference.System
        };

        var queue = Query(transaction, """
            SELECT q.display_name, q.publisher, q.provider, q.status, q.id, q.source_id, q.package_id,
                   q.version, q.architecture, q.is_selected, q.installer_sha256, q.installer_url,
                   (SELECT a.message FROM installation_attempts a WHERE a.queue_item_id = q.id
                    ORDER BY a.started_at_utc DESC, a.rowid DESC LIMIT 1)
            FROM queue_items q ORDER BY q.position, q.added_at_utc, q.id;
            """, row => new QueueEntry(
                row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3),
                row.GetString(4), row.GetString(5), row.GetString(6), OptionalText(row, 7),
                OptionalText(row, 8), row.GetBoolean(9), OptionalText(row, 10), OptionalText(row, 11),
                OptionalText(row, 12)));

        var installed = Query(transaction, """
            WITH ranked AS (
                SELECT display_name, publisher, provider, version, finished_at_utc, id,
                       ROW_NUMBER() OVER (
                           PARTITION BY provider, source_id, package_id
                           ORDER BY finished_at_utc DESC, id
                       ) AS rank
                FROM installation_attempts WHERE status = 'Completed' AND already_installed = 0
            )
            SELECT display_name, publisher, provider, version, finished_at_utc
            FROM ranked WHERE rank = 1 ORDER BY finished_at_utc DESC, id;
            """, row => new InstalledApplication(
                row.GetString(0), row.GetString(1), row.GetString(2),
                row.IsDBNull(3) ? null : row.GetString(3),
                DateTimeOffset.Parse(row.GetString(4), CultureInfo.InvariantCulture)));

        var profileItems = Query(transaction, """
            SELECT profile_id, category, display_name FROM profile_items ORDER BY profile_id, position;
            """, row => (Id: row.GetString(0), Item: new ProfileItem(row.GetString(1), row.GetString(2))))
            .ToLookup(entry => entry.Id, entry => entry.Item);
        var profiles = Query(transaction, """
            SELECT id, name, description FROM profiles ORDER BY name COLLATE NOCASE, id;
            """, row => new SoftwareProfile(row.GetString(1), row.GetString(2),
                profileItems[row.GetString(0)].ToArray()));

        var pendingCount = Convert.ToInt32(Scalar(transaction, """
            SELECT COUNT(*) FROM queue_items
            WHERE is_selected = 1 AND status IN ('Waiting', 'Downloading', 'Verifying', 'Installing');
            """), CultureInfo.InvariantCulture);
        var failedCount = Convert.ToInt32(Scalar(transaction,
            "SELECT COUNT(*) FROM installation_attempts WHERE status = 'Failed';"), CultureInfo.InvariantCulture);

        transaction.Commit();
        return new WorkspaceSnapshot(theme, queue, installed, profiles, pendingCount, failedCount);
    }

    public void SaveTheme(ThemePreference theme)
    {
        if (!Enum.IsDefined(theme))
            throw new ArgumentOutOfRangeException(nameof(theme));

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO preferences (key, value, updated_at_utc)
            VALUES ('theme', $theme, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
            ON CONFLICT(key) DO UPDATE
            SET value = excluded.value, updated_at_utc = excluded.updated_at_utc;
            """;
        command.Parameters.AddWithValue("$theme", theme.ToString());
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            DefaultTimeout = 5
        };

        var connection = new SqliteConnection(builder.ConnectionString);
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

    private static void Migrate(SqliteConnection connection)
    {
        using (var journal = connection.CreateCommand())
        {
            journal.CommandText = "PRAGMA journal_mode = WAL;";
            journal.ExecuteScalar();
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        var version = Convert.ToInt32(Scalar(transaction, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (version > Migrations.Length)
            throw new InvalidOperationException("The database requires a newer version of Universal Software Installer.");

        for (; version < Migrations.Length; version++)
        {
            string resource = MigrationPrefix + Migrations[version];
            using var stream = typeof(SqliteWorkspaceStore).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"The database migration {resource} is missing.");
            using var reader = new StreamReader(stream);
            using var command = CreateCommand(transaction, reader.ReadToEnd());
            command.ExecuteNonQuery();
            using var setVersion = CreateCommand(transaction, $"PRAGMA user_version = {version + 1};");
            setVersion.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static object? Scalar(SqliteTransaction transaction, string sql)
    {
        using var command = CreateCommand(transaction, sql);
        return command.ExecuteScalar();
    }

    private static List<T> Query<T>(SqliteTransaction transaction, string sql, Func<SqliteDataReader, T> map)
    {
        using var command = CreateCommand(transaction, sql);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(map(reader));

        return rows;
    }

    private static SqliteCommand CreateCommand(SqliteTransaction transaction, string sql)
    {
        var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static string? OptionalText(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);
}

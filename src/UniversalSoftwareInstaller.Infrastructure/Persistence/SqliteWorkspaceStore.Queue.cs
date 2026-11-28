using Microsoft.Data.Sqlite;
using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Infrastructure.Persistence;

public sealed partial class SqliteWorkspaceStore
{
    public bool AddToQueue(SoftwarePackage package) =>
        Execute("""
            INSERT INTO queue_items (id, position, provider, source_id, package_id, display_name, publisher, version,
                                     architecture, install_mode, status, added_at_utc, installer_sha256, installer_url)
            VALUES ($id, (SELECT COALESCE(MAX(position) + 1, 0) FROM queue_items), $provider, $source, $package,
                    $name, $publisher, $version, $architecture, 'Interactive', 'Waiting',
                    strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), $hash, $url)
            ON CONFLICT(provider, source_id, package_id) DO NOTHING;
            """, ("$id", Guid.NewGuid().ToString("N")), ("$provider", SoftwarePackage.Provider),
            ("$source", SoftwarePackage.SourceId), ("$package", package.Id), ("$name", package.Name),
            ("$publisher", package.Publisher), ("$version", package.Version),
            ("$architecture", package.Architecture), ("$hash", package.InstallerSha256), ("$url", package.InstallerUrl)) == 1;

    public void RemoveFromQueue(string id) =>
        Execute("""
            DELETE FROM queue_items
            WHERE id = $id AND status IN ('Waiting', 'Completed', 'Failed', 'Cancelled');
            """, ("$id", id));

    public void SetQueueSelection(string id, bool selected) =>
        Execute("""
            UPDATE queue_items SET is_selected = $selected
            WHERE id = $id AND status IN ('Waiting', 'Failed', 'Cancelled');
            """, ("$id", id), ("$selected", selected));

    public string? StartInstallation(string id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var update = CreateCommand(transaction, """
            UPDATE queue_items SET status = 'Verifying'
            WHERE id = $id AND is_selected = 1 AND status IN ('Waiting', 'Failed', 'Cancelled');
            """, ("$id", id));
        if (update.ExecuteNonQuery() != 1)
            return null;

        string attemptId = Guid.NewGuid().ToString("N");
        using var attempt = CreateCommand(transaction, """
            INSERT INTO installation_attempts (id, queue_item_id, provider, source_id, package_id, display_name,
                                               publisher, version, status, started_at_utc)
            SELECT $attempt, id, provider, source_id, package_id, display_name, publisher, version, 'Verifying',
                   strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            FROM queue_items WHERE id = $id;
            """, ("$attempt", attemptId), ("$id", id));
        attempt.ExecuteNonQuery();
        transaction.Commit();
        return attemptId;
    }

    public string StartDirectInstallation(SoftwarePackage package)
    {
        string attemptId = Guid.NewGuid().ToString("N");
        Execute("""
            INSERT INTO installation_attempts (id, provider, source_id, package_id, display_name,
                                               publisher, version, status, started_at_utc)
            VALUES ($attempt, $provider, $source, $package, $name, $publisher, $version, 'Verifying',
                    strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
            """, ("$attempt", attemptId), ("$provider", SoftwarePackage.Provider), ("$source", SoftwarePackage.SourceId),
            ("$package", package.Id), ("$name", package.Name), ("$publisher", package.Publisher), ("$version", package.Version));
        return attemptId;
    }

    public void FinishInstallation(string? id, string attemptId, InstallationOutcome outcome)
    {
        if (outcome.Stage is not (InstallationStage.Completed or InstallationStage.Failed or InstallationStage.Cancelled))
            throw new ArgumentException("An installation can only finish with a terminal status.", nameof(outcome));

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        string status = outcome.Stage.ToString();
        using var attempt = CreateCommand(transaction, """
            UPDATE installation_attempts
            SET status = $status, finished_at_utc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                exit_code = $code, message = $message, already_installed = $already
            WHERE id = $attempt AND queue_item_id IS $id AND finished_at_utc IS NULL;
            """, ("$status", status), ("$code", outcome.ExitCode), ("$message", outcome.Message),
            ("$already", outcome.AlreadyInstalled), ("$attempt", attemptId), ("$id", id));
        if (attempt.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The active installation attempt was not found.");

        if (id is not null)
        {
            using var queue = CreateCommand(transaction, """
                UPDATE queue_items
                SET status = $status, is_selected = CASE WHEN $status = 'Completed' THEN 0 ELSE is_selected END
                WHERE id = $id;
                """, ("$status", status), ("$id", id));
            queue.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public bool RecoverInterruptedInstallations()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var recover = CreateCommand(transaction, """
            UPDATE installation_attempts
            SET status = 'Cancelled', finished_at_utc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                message = 'Interrupted before confirmation. Check for a running installer before retrying.'
            WHERE finished_at_utc IS NULL;
            UPDATE queue_items SET status = 'Cancelled', is_selected = 0
            WHERE status IN ('Verifying', 'Downloading', 'Installing');
            """);
        bool recovered = recover.ExecuteNonQuery() != 0;
        transaction.Commit();
        return recovered;
    }

    private int Execute(string sql, params (string Key, object? Value)[] parameters)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        Bind(command, parameters);
        return command.ExecuteNonQuery();
    }

    private static SqliteCommand CreateCommand(
        SqliteTransaction transaction, string sql, params (string Key, object? Value)[] parameters)
    {
        var command = CreateCommand(transaction, sql);
        Bind(command, parameters);
        return command;
    }

    private static void Bind(SqliteCommand command, (string Key, object? Value)[] parameters)
    {
        foreach (var (key, value) in parameters)
            command.Parameters.AddWithValue(key, value ?? DBNull.Value);
    }
}

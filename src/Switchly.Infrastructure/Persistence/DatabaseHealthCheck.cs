using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Switchly.Infrastructure.Persistence;

/// <summary>Applies migrations and runs a trivial query to confirm the DB is usable.</summary>
public sealed class DatabaseHealthCheck
{
    private readonly SwitchlyDbContext _db;
    private readonly ILogger<DatabaseHealthCheck> _logger;

    public DatabaseHealthCheck(SwitchlyDbContext db, ILogger<DatabaseHealthCheck> logger)
    {
        _db = db;
        _logger = logger;
    }

    public bool Check()
    {
        try
        {
            ClearStaleSqliteMigrationLock();

            // Only invoke EF Core Migrate() when pending migrations actually exist so normal startups
            // do not needlessly acquire __EFMigrationsLock on SQLite.
            if (_db.Database.GetPendingMigrations().Any())
            {
                _db.Database.Migrate();
            }

            ConfigureSqlitePragmas();

            var count = _db.Profiles.Count();
            _logger.LogInformation("Database health check OK. Profiles={Count}", count);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Database health check failed.");
            return false;
        }
    }

    private void ClearStaleSqliteMigrationLock()
    {
        if (!_db.Database.IsSqlite())
        {
            return;
        }

        // SingleInstanceMutexGuard guarantees only one Switchly instance owns the local DB at startup;
        // any pre-existing row in __EFMigrationsLock is orphaned from a terminated previous run and would
        // otherwise cause EF Core 10 SqliteHistoryRepository.AcquireDatabaseLock() to spin indefinitely.
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            connection.Open();
        }

        try
        {
            using var existsCmd = connection.CreateCommand();
            existsCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock';";
            var tableExists = Convert.ToInt64(existsCmd.ExecuteScalar() ?? 0L) > 0;
            if (!tableExists)
            {
                return;
            }

            using var deleteCmd = connection.CreateCommand();
            deleteCmd.CommandText = "DELETE FROM \"__EFMigrationsLock\";";
            var cleared = deleteCmd.ExecuteNonQuery();
            if (cleared > 0)
            {
                _logger.LogWarning("Cleared {Count} orphaned EF Core migration lock row(s) from previous termination.", cleared);
            }
        }
        finally
        {
            if (shouldClose)
            {
                connection.Close();
            }
        }
    }

    private void ConfigureSqlitePragmas()
    {
        if (!_db.Database.IsSqlite())
        {
            return;
        }

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            connection.Open();
        }

        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
            cmd.ExecuteNonQuery();
        }
        finally
        {
            if (shouldClose)
            {
                connection.Close();
            }
        }
    }
}

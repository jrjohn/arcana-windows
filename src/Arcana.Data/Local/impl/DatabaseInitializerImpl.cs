using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;

namespace Arcana.Data.Local.Impl;

/// <summary>
/// Brings the SQLite database up to date with EF Core migrations, including databases made by
/// versions that used EnsureCreated and so have no migration history.
/// </summary>
public class DatabaseInitializerImpl : DatabaseInitializer
{
    private const string MigrationLockTable = "__EFMigrationsLock";

    private readonly AppDbContext _context;
    private readonly SampleDataSeeder _seeder;
    private readonly ILogger<DatabaseInitializerImpl> _logger;

    /// <summary>
    /// How long to wait for another copy of the application that is starting on the same file.
    /// </summary>
    public TimeSpan StartLockTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public DatabaseInitializerImpl(
        AppDbContext context,
        SampleDataSeeder seeder,
        ILogger<DatabaseInitializerImpl> logger)
    {
        _context = context;
        _seeder = seeder;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var path = _context.Database.GetDbConnection().DataSource;
        try
        {
            await using var startLock = await AcquireStartLockAsync(path, cancellationToken);
            await _context.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                await UpdateSchemaAsync(path, cancellationToken);
                await SeedIfEmptyAsync(cancellationToken);
            }
            finally
            {
                await _context.Database.CloseConnectionAsync();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogCritical(ex, "Database start-up failed for {DatabasePath}; the data was kept", path);
            if (ex is DatabaseInitializationException)
            {
                throw;
            }

            throw new DatabaseInitializationException(path, ex.Message, ex);
        }
    }

    /// <summary>
    /// Serialises start-up between processes. The operating system releases the file when a
    /// process dies, unlike EF Core's lock table, which would then block every later start.
    /// </summary>
    private async Task<FileStream> AcquireStartLockAsync(string path, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + StartLockTimeout;
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (DateTime.UtcNow >= deadline)
            {
                throw new DatabaseInitializationException(
                    path, "Another copy of the application is still starting. Close it and try again.", ex);
            }
            catch (IOException)
            {
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    private async Task UpdateSchemaAsync(string path, CancellationToken cancellationToken)
    {
        var tables = await ReadTableNamesAsync(cancellationToken);
        if (tables.Contains(MigrationLockTable))
        {
            // We hold the start lock, so this was left behind by a process that died.
            await _context.Database.ExecuteSqlRawAsync(
                $"DROP TABLE \"{MigrationLockTable}\"", cancellationToken);
        }

        var hasDataTables = tables.Any(IsDataTable);
        var applied = await _context.Database.GetAppliedMigrationsAsync(cancellationToken);
        if (hasDataTables && !applied.Any())
        {
            await AdoptDatabaseWithoutHistoryAsync(path, cancellationToken);
        }

        var pending = (await _context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        _logger.LogInformation("Applying database migrations: {Migrations}", string.Join(", ", pending));
        if (hasDataTables)
        {
            await MigrateWithBackupAsync(path, cancellationToken);
        }
        else
        {
            await _context.Database.MigrateAsync(cancellationToken);
        }
    }

    /// <summary>
    /// A database made by EnsureCreated already has the tables of the first migration. Checks that
    /// it really does, then records that migration as applied instead of running it.
    /// </summary>
    private async Task AdoptDatabaseWithoutHistoryAsync(string path, CancellationToken cancellationToken)
    {
        var baseline = _context.Database.GetMigrations().First();

        var missing = await ReadExpectedSchemaAsync(baseline, cancellationToken);
        missing.ExceptWith(await ReadSchemaAsync(_context.Database.GetDbConnection(), cancellationToken));
        if (missing.Count > 0)
        {
            throw new DatabaseInitializationException(
                path,
                "The file was made by an unknown version and lacks: " +
                string.Join("; ", missing.Order(StringComparer.Ordinal).Take(10)));
        }

        var history = _context.GetService<IHistoryRepository>();
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _context.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript(), cancellationToken);
        await _context.Database.ExecuteSqlRawAsync(
            history.GetInsertScript(new HistoryRow(baseline, ProductInfo.GetVersion())), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation("Existing database adopted at migration {Migration}", baseline);
    }

    /// <summary>
    /// EF Core gives each migration its own transaction, but statements that must run outside one (table
    /// rebuilds on SQLite use them) and earlier migrations of the same run are not undone. The copy is.
    /// </summary>
    private async Task MigrateWithBackupAsync(string path, CancellationToken cancellationToken)
    {
        var backupPath = $"{path}.{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak";
        var database = (SqliteConnection)_context.Database.GetDbConnection();

        await using (var backup = OpenBackup(backupPath))
        {
            database.BackupDatabase(backup);
        }

        try
        {
            await _context.Database.MigrateAsync(cancellationToken);
        }
        catch (Exception migrationError)
        {
            _logger.LogError(migrationError, "Migration failed; restoring {BackupPath}", backupPath);
            try
            {
                await using var backup = OpenBackup(backupPath);
                backup.BackupDatabase(database);
            }
            catch (SqliteException restoreError)
            {
                throw new DatabaseInitializationException(
                    path,
                    $"{migrationError.Message} The copy made before the update could not be put back " +
                    $"({restoreError.Message}); it is in {backupPath}",
                    migrationError);
            }

            File.Delete(backupPath);
            throw;
        }

        File.Delete(backupPath);
    }

    private static SqliteConnection OpenBackup(string backupPath)
    {
        // No pooling: a pooled handle would keep the file open and block the delete on Windows.
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = backupPath, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private async Task SeedIfEmptyAsync(CancellationToken cancellationToken)
    {
        // Every table, and past the soft-delete filters: rows the user deleted still count.
        foreach (var table in (await ReadTableNamesAsync(cancellationToken)).Where(IsDataTable))
        {
            var rows = await QueryAsync(
                _context.Database.GetDbConnection(),
                $"SELECT 1 FROM \"{table.Replace("\"", "\"\"")}\" LIMIT 1",
                cancellationToken);
            if (rows.Count > 0)
            {
                return;
            }
        }

        // One transaction: a half-seeded database would no longer be empty at the next start.
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _seeder.SeedAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        _logger.LogInformation("Sample data added to the new database");
    }

    private static bool IsDataTable(string table) => !table.StartsWith("__EF", StringComparison.Ordinal);

    private Task<HashSet<string>> ReadTableNamesAsync(CancellationToken cancellationToken) => QueryAsync(
        _context.Database.GetDbConnection(),
        "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite!_%' ESCAPE '!'",
        cancellationToken);

    private static async Task<HashSet<string>> ReadExpectedSchemaAsync(
        string migration, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(cancellationToken);
        await using var reference = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await reference.Database.MigrateAsync(migration, cancellationToken);
        return await ReadSchemaAsync(connection, cancellationToken);
    }

    private static Task<HashSet<string>> ReadSchemaAsync(
        DbConnection connection, CancellationToken cancellationToken) => QueryAsync(
        connection,
        """
        SELECT 'column ' || m.name || '.' || c.name || ' ' || c.type ||
               CASE c."notnull" WHEN 1 THEN ' NOT NULL' ELSE '' END ||
               CASE WHEN c.pk > 0 THEN ' KEY' ELSE '' END
          FROM sqlite_master m JOIN pragma_table_info(m.name) c
         WHERE m.type = 'table' AND m.name NOT LIKE 'sqlite!_%' ESCAPE '!' AND m.name NOT LIKE '!_!_EF%' ESCAPE '!'
        UNION ALL
        SELECT CASE i."unique" WHEN 1 THEN 'unique index ' ELSE 'index ' END || i.name || ' on ' || m.name
          FROM sqlite_master m JOIN pragma_index_list(m.name) i
         WHERE m.type = 'table' AND i.origin = 'c'
        """,
        cancellationToken);

    private static async Task<HashSet<string>> QueryAsync(
        DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}

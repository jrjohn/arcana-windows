#pragma warning disable EF1001 // MigrationsAssembly is internal; it is the only seam to add a test migration
using System.Reflection;
using Arcana.Data.Local;
using Arcana.Data.Local.Impl;
using Arcana.Domain.Entities;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Arcana.Infrastructure.Tests.Startup;

/// <summary>
/// The user's rows must survive every start-up, whatever state the file is in.
/// </summary>
public class DatabaseStartupTests : IDisposable
{
    private const string UserRow = "Code = 'USER-1' AND Name = 'Typed by the user'";

    private readonly StartupTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task FirstStart_ShouldCreateTheDatabaseWithSampleData()
    {
        await _host.StartAsync();

        _host.Count("Customers").Should().Be(5);
        _host.Count("Products").Should().Be(8);
        _host.Count("Orders").Should().Be(10);
        _host.Count("__EFMigrationsHistory").Should().BePositive();
    }

    [Fact]
    public async Task SecondStart_ShouldKeepTheUsersRowAndNotSeedAgain()
    {
        await _host.StartAsync(AddUserCustomerAsync);

        await _host.StartAsync();

        _host.Count("Customers", UserRow).Should().Be(1);
        _host.Count("Customers").Should().Be(6);
        _host.Count("Orders").Should().Be(10);
    }

    [Fact]
    public async Task Start_WhenTheUserDeletedEverything_ShouldNotBringTheSampleDataBack()
    {
        await _host.StartAsync();
        foreach (var table in new[] { "OrderItems", "Orders", "Products", "ProductCategories" })
        {
            _host.Execute($"DELETE FROM {table}");
        }

        _host.Execute("UPDATE Customers SET IsDeleted = 1");

        await _host.StartAsync();

        _host.Count("Customers").Should().Be(5);
        _host.Count("Customers", "IsDeleted = 0").Should().Be(0);
        _host.Count("Products").Should().Be(0);
    }

    [Fact]
    public async Task Start_OnAFileMadeByEnsureCreated_ShouldKeepItsRowsAndRecordTheMigration()
    {
        CreateLegacyDatabase();

        await _host.StartAsync(async context =>
        {
            var order = await context.Orders.Include(o => o.Items).Include(o => o.Customer).SingleAsync();
            order.OrderNumber.Should().Be("USER-ORDER-1");
            order.TotalAmount.Should().Be(1575.50m);
            order.Customer!.Name.Should().Be("Typed by the user");
            order.Items.Single().Quantity.Should().Be(3);

            (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        });
        await _host.StartAsync();

        _host.Count("Customers").Should().Be(1, "sample data belongs in an empty database only");
        _host.Count("Customers", UserRow).Should().Be(1);
    }

    [Fact]
    public async Task Start_OnAFileThatDoesNotMatchAnyVersion_ShouldRefuseAndKeepIt()
    {
        CreateLegacyDatabase();
        _host.Execute("ALTER TABLE Customers DROP COLUMN Notes");

        var error = (await StartFailsAsync()).Message;

        error.Should().Contain("column Customers.Notes TEXT").And.Contain(_host.DatabasePath);
        _host.Count("Customers", UserRow).Should().Be(1);
        _host.Count("sqlite_master", "name = '__EFMigrationsHistory'").Should().Be(0);
    }

    [Fact]
    public async Task Start_WhenTheFileIsNotADatabase_ShouldReportItAndLeaveTheFileAlone()
    {
        var content = Enumerable.Repeat((byte)'x', 5000).ToArray();
        await File.WriteAllBytesAsync(_host.DatabasePath, content);

        var error = await StartFailsAsync();

        error.Message.Should().Contain("not a database").And.Contain("has not been deleted");
        (await File.ReadAllBytesAsync(_host.DatabasePath)).Should().Equal(content);
    }

    [Fact]
    public async Task Start_WhenAMigrationFailsHalfway_ShouldPutTheDataBackAndReportTheError()
    {
        await _host.StartAsync(AddUserCustomerAsync);

        var error = await StartFailsAsync(services => UseExtraMigration<FailingMigration>(services));

        error.Message.Should().Contain("no_such_table");
        _host.Count("Customers", UserRow).Should().Be(1);
        _host.Count("Customers").Should().Be(6);
        BackupFiles().Should().BeEmpty();

        await _host.StartAsync();
        _host.Count("Customers").Should().Be(6);
    }

    [Fact]
    public async Task Start_WithANewMigration_ShouldApplyItAndKeepTheData()
    {
        await _host.StartAsync(AddUserCustomerAsync);

        await _host.StartAsync(configure: services => UseExtraMigration<AddNoteMigration>(services));

        _host.Count("Customers", $"{UserRow} AND ExtraNote = 'new'").Should().Be(1);
        BackupFiles().Should().BeEmpty();
    }

    [Fact]
    public async Task Start_WhenSeedingFails_ShouldLeaveTheDatabaseEmptySoTheNextStartSeedsIt()
    {
        await StartFailsAsync(services => services.AddScoped<SampleDataSeeder, HalfwaySeeder>());
        _host.Count("Customers").Should().Be(0);

        await _host.StartAsync();

        _host.Count("Customers").Should().Be(5);
    }

    [Fact]
    public async Task Start_AfterAProcessDiedWhileMigrating_ShouldNotWaitForItsLock()
    {
        _host.Execute(
            """
            CREATE TABLE "__EFMigrationsLock" ("Id" INTEGER NOT NULL PRIMARY KEY, "Timestamp" TEXT NOT NULL);
            INSERT INTO "__EFMigrationsLock" VALUES (1, '2026-01-01 00:00:00+00:00');
            """);

        await _host.StartAsync().WaitAsync(TimeSpan.FromMinutes(1));

        _host.Count("Customers").Should().Be(5);
    }

    [Fact]
    public async Task Start_WhileAnotherCopyIsStarting_ShouldWaitForIt()
    {
        var other = HoldStartLock();

        var start = Task.Run(() => _host.StartAsync());
        await Task.Delay(500);
        start.IsCompleted.Should().BeFalse();
        await other.DisposeAsync();
        await start;

        _host.Count("Customers").Should().Be(5);
    }

    [Fact]
    public async Task Start_WhenAnotherCopyNeverFinishesStarting_ShouldSaySo()
    {
        await using var other = HoldStartLock();
        await using var context = OpenContext();
        var initializer = new DatabaseInitializerImpl(
            context, Mock.Of<SampleDataSeeder>(), NullLogger<DatabaseInitializerImpl>.Instance)
        {
            StartLockTimeout = TimeSpan.FromMilliseconds(200),
        };

        var start = () => initializer.InitializeAsync();

        await start.Should().ThrowAsync<DatabaseInitializationException>().WithMessage("*Another copy*");
    }

    [Fact]
    public void Migrations_ShouldMatchTheModel()
    {
        using var context = new AppDbContextDesignTimeFactory().CreateDbContext([]);

        context.Database.HasPendingModelChanges().Should().BeFalse(
            "a model change needs: dotnet ef migrations add <Name> (AGENTS.md R9)");
    }

    private static async Task AddUserCustomerAsync(AppDbContext context)
    {
        context.Customers.Add(new Customer { Code = "USER-1", Name = "Typed by the user" });
        await context.SaveChangesAsync();
    }

    private async Task<DatabaseInitializationException> StartFailsAsync(
        Action<IServiceCollection>? configure = null)
    {
        var start = () => _host.StartAsync(configure: configure);
        return (await start.Should().ThrowAsync<DatabaseInitializationException>()).Which;
    }

    /// <summary>
    /// Schema and rows written by the EnsureCreated start-up of release 1.3.15.
    /// </summary>
    private void CreateLegacyDatabase()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("legacy-ensure-created.sql")!;
        using var reader = new StreamReader(stream);
        _host.Execute(reader.ReadToEnd());
    }

    private FileStream HoldStartLock() => new(
        _host.DatabasePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private string[] BackupFiles() =>
        Directory.GetFiles(Path.GetDirectoryName(_host.DatabasePath)!, "*.bak");

    private AppDbContext OpenContext() => new(
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_host.DatabasePath}").Options);

    private void UseExtraMigration<TMigration>(IServiceCollection services) where TMigration : Migration
    {
        services.AddScoped(_ => new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={_host.DatabasePath}")
                .ReplaceService<IMigrationsAssembly, ExtraMigrationsAssembly<TMigration>>()
                .Options));
    }

    private sealed class ExtraMigrationsAssembly<TMigration>(
        ICurrentDbContext currentContext,
        IDbContextOptions options,
        IMigrationsIdGenerator idGenerator,
        IDiagnosticsLogger<DbLoggerCategory.Migrations> logger)
        : MigrationsAssembly(currentContext, options, idGenerator, logger)
        where TMigration : Migration
    {
        public override IReadOnlyDictionary<string, TypeInfo> Migrations =>
            new SortedList<string, TypeInfo>(base.Migrations.ToDictionary(m => m.Key, m => m.Value))
            {
                ["99990101000000_Extra"] = typeof(TMigration).GetTypeInfo(),
            };
    }

    [Migration("99990101000000_Extra")]
    public class FailingMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM OrderItems", suppressTransaction: true);
            migrationBuilder.Sql("DELETE FROM Orders", suppressTransaction: true);
            migrationBuilder.Sql("DELETE FROM Customers", suppressTransaction: true);
            migrationBuilder.Sql("INSERT INTO no_such_table VALUES (1)");
        }
    }

    [Migration("99990101000000_Extra")]
    public class AddNoteMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE Customers ADD COLUMN ExtraNote TEXT NOT NULL DEFAULT 'new'");
        }
    }

    public class HalfwaySeeder(AppDbContext context) : SampleDataSeeder
    {
        public async Task SeedAsync(CancellationToken cancellationToken = default)
        {
            await AddUserCustomerAsync(context);
            throw new InvalidOperationException("seeding stopped halfway");
        }
    }
}

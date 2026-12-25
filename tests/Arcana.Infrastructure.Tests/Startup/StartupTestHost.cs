using Arcana.Data.Local;
using Arcana.Infrastructure.DependencyInjection;
using Arcana.Plugins.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Arcana.Infrastructure.Tests.Startup;

/// <summary>
/// Starts the real production container on a private data directory. Only the three services that
/// need WinUI are replaced, because App.xaml.cs cannot be built outside Windows.
/// </summary>
internal sealed class StartupTestHost : IDisposable
{
    public string DataDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "arcana-start-" + Guid.NewGuid().ToString("N"));

    public string DatabasePath => Path.Combine(DataDirectory, "data", "arcana.db");

    public StartupTestHost()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
    }

    public ServiceProvider BuildContainer(Action<IServiceCollection>? configure = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["App:DataDirectory"] = DataDirectory })
            .Build();

        var services = new ServiceCollection();
        services.AddArcanaServices(configuration);
        services.AddSingleton(Mock.Of<INavigationService>());
        services.AddSingleton(Mock.Of<WindowService>());
        services.AddSingleton(Mock.Of<INavGraph>());
        configure?.Invoke(services);

        return services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>
    /// What App.xaml.cs does with the database on every launch, then an optional user session.
    /// </summary>
    public async Task StartAsync(
        Func<AppDbContext, Task>? session = null, Action<IServiceCollection>? configure = null)
    {
        await using var container = BuildContainer(configure);
        await using (var scope = container.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        }

        if (session != null)
        {
            await using var scope = container.CreateAsyncScope();
            await session(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }
    }

    public void Execute(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public long Count(string table, string where = "1 = 1")
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\" WHERE {where}";
        return (long)command.ExecuteScalar()!;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        connection.Open();
        return connection;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Serilog keeps today's log open for the life of the process; Windows then refuses.
        }
    }
}

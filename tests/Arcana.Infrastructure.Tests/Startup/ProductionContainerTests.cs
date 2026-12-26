using System.Text.RegularExpressions;
using Arcana.Core.Common;
using Arcana.Core.Security;
using Arcana.Data.Local;
using Arcana.Domain.Services;
using Arcana.Plugins.Contracts;
using Arcana.Plugins.Core;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Arcana.Infrastructure.Tests.Startup;

public class ProductionContainerTests : IDisposable
{
    private readonly StartupTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Container_WithValidation_ShouldResolveEverythingStartupNeeds()
    {
        await using var container = _host.BuildContainer();

        // Resolved from the root by App.xaml.cs, MainWindow and the document pages.
        Type[] singletons =
        [
            typeof(PluginManager), typeof(IPluginManager), typeof(NetworkMonitor), typeof(IMenuRegistry),
            typeof(CommandService), typeof(LocalizationService), typeof(IViewRegistry), typeof(DocumentManager),
            typeof(UnitOfWorkFactory),
        ];
        foreach (var service in singletons)
        {
            container.GetRequiredService(service).Should().NotBeNull();
        }

        await using var scope = container.CreateAsyncScope();
        Type[] scoped =
        [
            typeof(DatabaseInitializer), typeof(AppDbContext), typeof(OrderService), typeof(CustomerService),
            typeof(ProductService), typeof(AuthService), typeof(AuthorizationService), typeof(UnitOfWork),
        ];
        foreach (var service in scoped)
        {
            scope.ServiceProvider.GetRequiredService(service).Should().NotBeNull();
        }
    }

    [Fact]
    public async Task PluginStartup_ShouldActivateABuiltInPlugin()
    {
        await using var container = _host.BuildContainer();
        var manager = container.GetRequiredService<PluginManager>();
        var plugin = new ProbePlugin();

        manager.RegisterBuiltInPlugin(plugin);
        await manager.DiscoverPluginsAsync();
        await manager.ActivateAllAsync();

        plugin.Documents.Should().BeSameAs(container.GetRequiredService<DocumentManager>());
    }

    /// <summary>
    /// App.xaml.cs only compiles on Windows, so its two known start-up faults are checked as text.
    /// </summary>
    [Fact]
    public void AppCompositionRoot_ShouldNotRegisterATypeAsItselfOrBypassMigrations()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Arcana.Windows.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found");
        }

        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "Arcana.App", "App.xaml.cs"));

        Regex.IsMatch(source, @"Add(Singleton|Scoped|Transient)<(\w+), \2>").Should().BeFalse();
        source.Should().NotContain("EnsureDeleted").And.NotContain("EnsureCreated");
        source.Should().Contain("GetRequiredService<DatabaseInitializer>().InitializeAsync()");
    }

    private sealed class ProbePlugin : PluginBase
    {
        public DocumentManager? Documents { get; private set; }

        public override PluginMetadata Metadata { get; } = new()
        {
            Id = "test.probe",
            Name = "Probe",
            Version = new Version(1, 0, 0),
        };

        protected override Task OnActivateAsync(IPluginContext context)
        {
            Documents = context.GetRequiredService<DocumentManager>();
            return Task.CompletedTask;
        }
    }
}

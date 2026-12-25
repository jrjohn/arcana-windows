using Arcana.App.Navigation;
using Arcana.App.Plugins;
using Arcana.App.Services;
using Arcana.App.ViewModels;
using Arcana.App.ViewModels.Orders;
using Arcana.Data.Local;
using Arcana.Infrastructure.DependencyInjection;
using Arcana.Plugins.Contracts;
using Arcana.Plugins.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;

namespace Arcana.App;

/// <summary>
/// Application entry point.
/// </summary>
public partial class App : Application
{
    private Window? _window;
    private IHost? _host;

    public static IServiceProvider Services { get; private set; } = null!;
    public static IConfiguration Configuration { get; private set; } = null!;
    public static Window? MainWindow { get; private set; }

    public App()
    {
        this.InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            await StartAsync();
        }
        catch (Exception ex)
        {
            // Without this the process just disappears: nothing awaits an async void method.
            StartupFailureReporter.Report(ex);
            Environment.Exit(1);
        }
    }

    private async Task StartAsync()
    {
        // Build configuration
        Configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
            .Build();

        // Build host
        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                services.AddArcanaServices(Configuration);
                services.AddSingleton<MainWindow>();

                // Register Navigation Service
                services.AddSingleton<INavigationService, DynamicNavigationService>();

                // Register Window Service
                services.AddSingleton<Arcana.Plugins.Contracts.WindowService, Navigation.WinUIWindowService>();

                // Register App Services
                services.AddSingleton<ThemeService>();
                services.AddSingleton<AppSettingsService>();

                // Register NavGraph (both as concrete type and interface for plugins)
                services.AddSingleton<NavGraph>();
                services.AddSingleton<INavGraph>(sp => sp.GetRequiredService<NavGraph>());

                // Register ViewModels
                services.AddTransient<PluginManagerViewModel>();
                services.AddTransient<OrderListViewModel>();
                services.AddTransient<OrderDetailViewModel>();
            })
            .Build();

        Services = _host.Services;

        // Initialize database
        await InitializeDatabaseAsync();

        // Initialize plugins
        await InitializePluginsAsync();

        // Show main window
        _window = Services.GetRequiredService<MainWindow>();
        MainWindow = _window;

        // Apply saved language before UI is shown
        ApplyLanguageSettings();

        // Apply saved theme after content is loaded
        if (_window.Content is FrameworkElement rootElement)
        {
            rootElement.Loaded += OnRootElementLoaded;
        }

        _window.Activate();
    }

    private void ApplyLanguageSettings()
    {
        var settingsService = Services.GetRequiredService<AppSettingsService>();
        var localizationService = Services.GetRequiredService<LocalizationService>();

        var savedLanguage = settingsService.LanguageCode;
        if (!string.IsNullOrEmpty(savedLanguage))
        {
            localizationService.SetCulture(savedLanguage);
        }
    }

    private void OnRootElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement rootElement)
        {
            rootElement.Loaded -= OnRootElementLoaded;

            var settingsService = Services.GetRequiredService<AppSettingsService>();
            var themeService = Services.GetRequiredService<ThemeService>();
            var savedThemeId = settingsService.ThemeId;

            themeService.ApplyTheme(savedThemeId, rootElement);
        }
    }

    private static async Task InitializeDatabaseAsync()
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
    }

    private async Task InitializePluginsAsync()
    {
        var pluginManager = Services.GetRequiredService<PluginManager>();

        // Register all built-in plugins
        pluginManager.RegisterBuiltInPlugin(new CoreMenuPlugin());
        pluginManager.RegisterBuiltInPlugin(new SystemPlugin());
        pluginManager.RegisterBuiltInPlugin(new OrderModulePlugin());
        pluginManager.RegisterBuiltInPlugin(new CustomerModulePlugin());
        pluginManager.RegisterBuiltInPlugin(new ProductModulePlugin());

        // Discover external plugins from plugins directory
        await pluginManager.DiscoverPluginsAsync();

        // Activate all plugins
        await pluginManager.ActivateAllAsync();
    }
}

using Arcana.Core.Common;
using Arcana.Core.Security;
using Arcana.Data.Dao;
using Arcana.Data.Dao.Impl;
using Arcana.Data.Local;
using Arcana.Data.Local.Impl;
using Arcana.Data.Repository;
using Arcana.Data.Repository.Impl;
using Arcana.Domain.Services;
using Arcana.Domain.Validation;
using Arcana.Infrastructure.Platform;
using Arcana.Infrastructure.Security;
using Arcana.Infrastructure.Services.Impl;
using Arcana.Infrastructure.Localization;
using Arcana.Plugins.Contracts;
using Arcana.Plugins.Contracts.Manifest;
using Arcana.Plugins.Core;
using Arcana.Plugins.Services;
using Arcana.Plugins.Services.Impl;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using CoreCommon = Arcana.Core.Common;
using DataRepository = Arcana.Data.Repository;

namespace Arcana.Infrastructure.DependencyInjection;

/// <summary>
/// Service collection extensions for dependency injection.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds all application services.
    /// </summary>
    public static IServiceCollection AddArcanaServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Configuration
        services.AddSingleton(configuration);

        // Logging
        services.AddLogging(builder =>
        {
            var logger = new LoggerConfiguration()
                .ReadFrom.Configuration(configuration)
                .Enrich.FromLogContext()
                .WriteTo.File(
                    Path.Combine(GetDataDirectory(configuration), "logs", "app-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7)
                .CreateLogger();

            builder.AddSerilog(logger);
        });

        // Core services
        services.AddCoreServices();

        // Security services
        services.AddSecurityServices(configuration);

        // Data services
        services.AddDataServices(configuration);

        // Domain services
        services.AddDomainServices();

        // Plugin services
        services.AddPluginServices();

        return services;
    }

    /// <summary>
    /// Adds core services.
    /// </summary>
    public static IServiceCollection AddCoreServices(this IServiceCollection services)
    {
        services.AddSingleton<NetworkMonitor, NetworkMonitorImpl>();
        services.AddSingleton<LocalizationService, LocalizationServiceImpl>();

        return services;
    }

    /// <summary>
    /// Adds security and authentication services.
    /// </summary>
    public static IServiceCollection AddSecurityServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Password hasher
        services.AddSingleton<PasswordHasher, PasswordHasherImpl>();

        // Token service with configuration
        services.AddSingleton<TokenService>(sp =>
        {
            var options = new TokenServiceOptions();
            configuration.GetSection("Security:Token").Bind(options);
            return new TokenServiceImpl(options);
        });

        // Current user service (singleton for desktop app)
        services.AddSingleton<CurrentUserService, CurrentUserServiceImpl>();

        // Auth service (scoped to use DbContext)
        services.AddScoped<AuthService, AuthServiceImpl>();

        // Authorization service
        services.AddScoped<AuthorizationService, AuthorizationServiceImpl>();

        return services;
    }

    /// <summary>
    /// Adds data layer services (DAOs, Repositories, Unit of Work).
    /// </summary>
    public static IServiceCollection AddDataServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Database context
        var dbPath = Path.Combine(GetDataDirectory(configuration), "data", "arcana.db");

        // Ensure directory exists
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        // Registers the scoped AppDbContext too. A separate AddDbContext would make the options
        // scoped, and the singleton factory could then not be created with scope validation on.
        services.AddDbContextFactory<AppDbContext>(options =>
        {
            options.UseSqlite($"Data Source={dbPath}");
        });

        // Start-up: migrations, then sample data for an empty database
        services.AddScoped<DatabaseInitializer, DatabaseInitializerImpl>();
        services.AddScoped<SampleDataSeeder, SampleDataSeederImpl>();

        // DAOs (EF Core access is isolated here)
        services.AddScoped<CustomerDao, CustomerDaoImpl>();
        services.AddScoped<OrderDao, OrderDaoImpl>();
        services.AddScoped<ProductDao, ProductDaoImpl>();

        // Generic repository (Arcana.Core.Common.Repository<T> → RepositoryImpl<T>)
        services.AddScoped(typeof(CoreCommon.Repository<>), typeof(DataRepository.RepositoryImpl<>));
        services.AddScoped(typeof(CoreCommon.Repository<,>), typeof(DataRepository.RepositoryImpl<,>));

        // Entity-specific repositories (inject corresponding DAOs)
        services.AddScoped<OrderRepository, OrderRepositoryImpl>();
        services.AddScoped<CustomerRepository, CustomerRepositoryImpl>();
        services.AddScoped<ProductRepository, ProductRepositoryImpl>();

        // Unit of Work
        services.AddScoped<UnitOfWork, UnitOfWorkImpl>();
        services.AddSingleton<UnitOfWorkFactory, UnitOfWorkFactoryImpl>();

        return services;
    }

    /// <summary>
    /// Adds domain layer services (service impls in Infrastructure).
    /// </summary>
    public static IServiceCollection AddDomainServices(this IServiceCollection services)
    {
        // Service implementations (interfaces are in Arcana.Domain.Services)
        services.AddScoped<OrderService, OrderServiceImpl>();
        services.AddScoped<CustomerService, CustomerServiceImpl>();
        services.AddScoped<ProductService, ProductServiceImpl>();

        // Validators
        services.AddValidatorsFromAssemblyContaining<OrderValidator>();

        return services;
    }

    /// <summary>
    /// Adds plugin system services.
    /// </summary>
    public static IServiceCollection AddPluginServices(this IServiceCollection services)
    {
        // Plugin infrastructure
        services.AddSingleton<IMessageBus, MessageBus>();
        services.AddSingleton<IEventAggregator, EventAggregator>();
        services.AddSingleton<ISharedStateStore, SharedStateStore>();
        services.AddSingleton<CommandService, CommandServiceImpl>();
        services.AddSingleton<IMenuRegistry, MenuRegistry>();
        services.AddSingleton<IViewRegistry, ViewRegistry>();
        services.AddSingleton<DocumentManager, DocumentManagerImpl>();

        // Plugin health monitor
        services.AddSingleton<PluginHealthMonitor>();

        // Manifest and lazy loading services
        services.AddSingleton<ManifestService, ManifestServiceImpl>();
        services.AddSingleton<ActivationEventService>();
        services.AddSingleton<IActivationEventService>(sp =>
            sp.GetRequiredService<ActivationEventService>());
        services.AddSingleton<LazyContributionService>();

        // Plugin manager (core)
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<PluginManager>>();
            var pluginsPath = Path.Combine(AppContext.BaseDirectory, "plugins");
            var manager = new PluginManager(sp, logger, pluginsPath);

            // Initialize lazy loading
            var manifestService = sp.GetRequiredService<ManifestService>();
            var activationService = sp.GetRequiredService<ActivationEventService>();
            var lazyContribService = sp.GetRequiredService<LazyContributionService>();
            manager.InitializeLazyLoading(manifestService, activationService, lazyContribService);

            return manager;
        });

        // Plugin manager service (full-featured, implements IPluginManager)
        services.AddSingleton<IPluginManager>(sp =>
        {
            var pluginManager = sp.GetRequiredService<PluginManager>();
            var healthMonitor = sp.GetRequiredService<PluginHealthMonitor>();
            var logger = sp.GetRequiredService<ILogger<PluginManagerService>>();
            var pluginsPath = Path.Combine(AppContext.BaseDirectory, "plugins");
            return new PluginManagerService(pluginManager, healthMonitor, logger, pluginsPath);
        });

        return services;
    }

    /// <summary>
    /// Folder for the database and the logs. "App:DataDirectory" overrides the per-user default,
    /// which is what lets tests start the real container without touching the user's data.
    /// </summary>
    private static string GetDataDirectory(IConfiguration configuration)
    {
        var configured = configuration["App:DataDirectory"];
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arcana")
            : Environment.ExpandEnvironmentVariables(configured);
    }
}

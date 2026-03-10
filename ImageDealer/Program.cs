using ImageDealer;
using ImageDealer.Handlers;
using ImageDealer.Helpers;
using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using System.Diagnostics;
using System.Reflection;

/// <summary>
/// Application entry point and composition root that configures hosting,
/// dependency injection, HTTP clients, background services and logging
/// for the ImageDealer Windows service.
/// </summary>
public static partial class Program
{
    public static IServiceProvider? HostServices { get; set; }

    public static void Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        // Early exit for standalone rename tool
        if (args is { Length: > 0 } && args.Contains("--rename-images", StringComparer.OrdinalIgnoreCase))
        {
            ImageDealerRenamer.RenameImages();
            return;
        }

        // Early exit for benchmark modes (loads DevTools via reflection)
        if (args is { Length: > 0 } && (
            args.Contains("--benchmark-compress", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--benchmark-upload", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--benchmark-algorithm", StringComparer.OrdinalIgnoreCase)))
        {
            var devToolsPath = Path.Combine(AppContext.BaseDirectory, "ImageDealer.DevTools.dll");
            var asm = Assembly.LoadFrom(devToolsPath);
            var type = asm.GetType("ImageDealer.DevTools.DevToolsRunner")
                ?? throw new InvalidOperationException($"DevToolsRunner type not found in ImageDealer.DevTools (assembly: {asm.FullName})");
            var method = type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)
                ?? throw new InvalidOperationException($"DevToolsRunner.Run method not found (type: {type.FullName})");
            var exitCode = method.Invoke(null, [args]) as int? ?? 1;
            Environment.Exit(exitCode);
        }

        // Windows Service configuration
        builder.Services.AddWindowsService(options => options.ServiceName = "ImageDealer");
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));

        string baseDir = !builder.Environment.IsDevelopment() ? AppContext.BaseDirectory : "";

        // Configuration (alphabetical)
        builder.Services.Configure<ApiConfiguration>(builder.Configuration.GetSection(ApiConfiguration.SectionName));
        builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ApiConfiguration>>().Value);

        builder.Services.Configure<ImageDealerConfiguration>(builder.Configuration.GetSection(ImageDealerConfiguration.SectionName));
        builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerConfiguration>>().Value);

        var secrets = KeycloakSecretsLoader.Load(Path.Combine(baseDir, builder.Configuration["KeycloakSecretsFilePath"]!));
        builder.Services.Configure<KeycloakConfiguration>(configuration =>
        {
            builder.Configuration.GetSection(KeycloakConfiguration.SectionName).Bind(configuration);
            configuration.Username = secrets.Username;
            configuration.Password = secrets.Password;
        });
        builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<KeycloakConfiguration>>().Value);

        // HTTP services (typed clients with HttpClient injected)
        builder.Services.AddTransient<KeycloakTokenHandler>();
        builder.Services.AddHttpClient<IKeycloakService, KeycloakService>()
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri(builder.Configuration["Keycloak:BaseAddress"]!);
                client.Timeout = TimeSpan.FromSeconds(30);
            });

        builder.Services.AddHttpClient("NetworkHealth")
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri(builder.Configuration["Api:BaseAddress"]!);
                client.Timeout = TimeSpan.FromSeconds(10);
            });

        builder.Services.AddHttpClient<IProductImageUpdateService, ProductImageUpdateService>()
            .AddHttpMessageHandler<KeycloakTokenHandler>()
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri(builder.Configuration["Api:BaseAddress"] + builder.Configuration["Api:ProductsEndpoint"]);
                client.Timeout = TimeSpan.FromSeconds(
                    builder.Configuration.GetValue<int?>("ImageDealer:ProductUpdateHttpTimeoutSeconds") is { } productTimeout && productTimeout > 0
                        ? productTimeout
                        : 15);
            });

        builder.Services.AddHttpClient<IS3UrlService, S3UrlService>()
            .AddHttpMessageHandler<KeycloakTokenHandler>()
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri(builder.Configuration["Api:BaseAddress"] + builder.Configuration["Api:S3UrlEndpoint"]);
                client.Timeout = TimeSpan.FromSeconds(
                    builder.Configuration.GetValue<int?>("ImageDealer:UploadHttpTimeoutSeconds") is { } uploadTimeout && uploadTimeout > 0
                        ? uploadTimeout
                        : 10);
            });

        builder.Services.AddHttpClient<IS3UploadService, S3UploadService>()
            .ConfigureHttpClient(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(
                    builder.Configuration.GetValue<int?>("ImageDealer:UploadHttpTimeoutSeconds") is { } uploadTimeout && uploadTimeout > 0
                        ? uploadTimeout
                        : 10);
            });

        // Auth and token services
        builder.Services.AddSingleton<IKeycloakTokenCache, KeycloakTokenCache>();

        // Core singletons
        builder.Services.AddSingleton<IProductUpdateKeyStore, ProductUpdateKeyStore>();
        builder.Services.AddSingleton<BatchedProductImageUpdateService>();
        builder.Services.AddSingleton<IProductImageUpdateQueue>(sp => sp.GetRequiredService<BatchedProductImageUpdateService>());
        builder.Services.AddSingleton<IFileProcessorService, FileProcessorService>();
        builder.Services.AddSingleton<IImageCompressionService, ImageCompressionService>();
        builder.Services.AddSingleton<IStatusFailureCounters>(sp => new StatusFailureCounters(
            sp.GetService<CompressionRetryBackgroundService>(),
            sp.GetService<UploadStagingRetryBackgroundService>(),
            sp.GetService<UploadRetryBackgroundService>(),
            sp.GetService<BatchedProductImageUpdateService>()));
        builder.Services.AddSingleton<IStatusBuilder, StatusBuilder>();
        builder.Services.AddSingleton<NamedPipeServer>();
        builder.Services.AddSingleton<NetworkHealthService>();
        builder.Services.AddSingleton<INetworkHealthService>(sp => sp.GetRequiredService<NetworkHealthService>());
        builder.Services.AddSingleton<IProcessingController, ProcessingControllerService>();
        builder.Services.AddSingleton<IStatusUpdateNotifier, StatusUpdateNotifier>();

        // Background services (infrastructure: network first, then auth, UI)
        builder.Services.AddHostedService(sp => sp.GetRequiredService<NetworkHealthService>());
        builder.Services.AddHostedService<KeycloakTokenRefreshService>();
        builder.Services.AddHostedService<NamedPipeServer>(sp => sp.GetRequiredService<NamedPipeServer>());

        // Background services (image pipeline: compress, upload, retries, product updates)
        builder.Services.AddHostedService(sp => sp.GetRequiredService<BatchedProductImageUpdateService>());
        builder.Services.AddHostedService<CompressionRetryBackgroundService>();
        builder.Services.AddHostedService<ImageDealerBackgroundService>();
        builder.Services.AddHostedService<ImageUploadBackgroundService>();
        builder.Services.AddHostedService<UploadStagingRetryBackgroundService>();
        builder.Services.AddHostedService<UploadRetryBackgroundService>();
        builder.Services.AddHostedService<DeadLetterRetryBackgroundService>();

        // Auto-feed test images (loads TestImageFeederBackgroundService from DevTools when enabled)
        var autoFeedEnabled = args.Contains("--dev-auto-feed", StringComparer.OrdinalIgnoreCase)
            || builder.Configuration.GetValue<bool>("DevTools:AutoFeed:Enabled");
        if (autoFeedEnabled)
        {
            var devToolsPath = Path.Combine(AppContext.BaseDirectory, "ImageDealer.DevTools.dll");
            var devToolsAsm = Assembly.LoadFrom(devToolsPath);
            var feederType = devToolsAsm.GetType("ImageDealer.DevTools.TestImageFeederBackgroundService")
                ?? throw new InvalidOperationException($"TestImageFeederBackgroundService not found in ImageDealer.DevTools (assembly: {devToolsAsm.FullName})");
            builder.Services.AddSingleton(typeof(Microsoft.Extensions.Hosting.IHostedService), feederType);
        }

        // Serilog file logging (MEL filters by LogLevel; Serilog receives and writes to file)
        var logPath = Path.Combine(AppContext.BaseDirectory, "logs", "imagedealer-.log");
        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(logPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .CreateLogger();
        builder.Logging.AddSerilog(serilogLogger, dispose: true);

        // Build and run
        var host = builder.Build();
        HostServices = host.Services;

        var config = host.Services.GetRequiredService<ImageDealerConfiguration>();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ImageDealer.Startup");
        StartupFolderInitializer.Initialize(config, logger);
        StartupFolderInitializer.InitializeMetadataFiles(config, logger);

        GlobalExceptionLogging.Wire(baseDir == "" ? AppContext.BaseDirectory : baseDir,
            config.UnhandledLogFileName);
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

        host.Run();
    }
}
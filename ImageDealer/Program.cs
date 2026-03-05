using ImageDealer;
using ImageDealer.Handlers;
using ImageDealer.Helpers;
using ImageDealer.Logging;
using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using ImageDealer.Monitoring;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Reflection;

public static partial class Program
{
    public static IServiceProvider? HostServices { get; set; }

    public static void Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        // Early helper for test-only rename scenario
        if (args is { Length: > 0 } && args.Contains("--rename-images", StringComparer.OrdinalIgnoreCase))
        {
            // Reuse BasePath + IncomingFolder from configuration to keep behaviour consistent
            var tempConfig = builder.Configuration.GetSection(ImageDealerConfiguration.SectionName).Get<ImageDealerConfiguration>() ?? new ImageDealerConfiguration();
            ImageDealerRenamer.RenameImages();
            return;
        }

        // Windows Service configuration
        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = "ImageDealer";
        });
        builder.Services.Configure<HostOptions>(options =>
        {
            options.ShutdownTimeout = TimeSpan.FromSeconds(30);
        });

        // Persistent Performance Logging
        string baseDir = !builder.Environment.IsDevelopment() ? AppContext.BaseDirectory : "";
        bool enablePerfLogging = builder.Configuration.GetValue("ImageDealer:EnablePerformanceLogging", true);
        builder.Services.AddKeyedSingleton("compression", new FileLogger(Path.Combine(baseDir, "logs/compression.log"), enablePerfLogging));
        builder.Services.AddKeyedSingleton("compression_algorithm_performance", new FileLogger(Path.Combine(baseDir, "logs/compression_algorithm_performance.log"), enablePerfLogging));
        builder.Services.AddKeyedSingleton("upload", new FileLogger(Path.Combine(baseDir, "logs/upload.log"), enablePerfLogging));
        builder.Services.AddKeyedSingleton("metrics", new FileLogger(Path.Combine(baseDir, "logs/system_metrics.log"), enablePerfLogging));
        builder.Services.AddKeyedSingleton("default", new FileLogger(Path.Combine(baseDir, "logs/default.log"), enablePerfLogging));

        // Configurations
        builder.Services.Configure<TestingConfiguration>(
            builder.Configuration.GetSection(TestingConfiguration.SectionName));
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TestingConfiguration>>().Value);

        var secrets = KeycloakSecretsLoader.Load(Path.Combine(baseDir, builder.Configuration["KeycloakSecretsFilePath"]!));
        builder.Services.Configure<KeycloakConfiguration>(configuration =>
        {
            builder.Configuration.GetSection(KeycloakConfiguration.SectionName).Bind(configuration);

            configuration.Username = secrets.Username;
            configuration.Password = secrets.Password;
        });
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<KeycloakConfiguration>>().Value);

        builder.Services.Configure<ApiConfiguration>(
            builder.Configuration.GetSection(ApiConfiguration.SectionName));
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ApiConfiguration>>().Value);

        builder.Services.Configure<ImageDealerConfiguration>(
            builder.Configuration.GetSection(ImageDealerConfiguration.SectionName));
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerConfiguration>>().Value);

        // Services and Handlers
        builder.Services.AddSingleton<SystemMetricsCollector>();
        builder.Services.AddHostedService<SystemMetricsBackgroundService>();

        builder.Services.AddHttpClient<IKeycloakService, KeycloakService>()
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri(builder.Configuration["Keycloak:BaseAddress"]!);
                client.Timeout = TimeSpan.FromSeconds(30);
            });

        builder.Services.AddSingleton<IKeycloakTokenCache, KeycloakTokenCache>();

        if (!(builder.Configuration.GetValue<bool>("Testing:Enabled") && builder.Configuration.GetValue<bool>("Testing:OnlyImageDealer")))
        {
            builder.Services.AddHostedService<KeycloakTokenRefreshService>();
        }

        builder.Services.AddTransient<KeycloakTokenHandler>();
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

        builder.Services.AddHttpClient<IS3UploadService, S3UploadService>()
            .ConfigureHttpClient(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(
                    builder.Configuration.GetValue<int?>("ImageDealer:UploadHttpTimeoutSeconds") is { } uploadTimeout && uploadTimeout > 0
                        ? uploadTimeout
                        : 10);
            });

        builder.Services.AddHttpClient("NetworkHealth")
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri(builder.Configuration["Api:BaseAddress"]!);
                client.Timeout = TimeSpan.FromSeconds(10);
            });

        builder.Services.AddSingleton<BatchedProductImageUpdateService>();
        builder.Services.AddSingleton<IProductImageUpdateQueue>(sp => sp.GetRequiredService<BatchedProductImageUpdateService>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<BatchedProductImageUpdateService>());

        builder.Services.AddSingleton<IImageCompressionService, ImageCompressionServiceNEW>();
        builder.Services.AddSingleton<IFileProcessorService, FileProcessorService>();
        builder.Services.AddSingleton<ProcessingControllerService>();
        builder.Services.AddSingleton<StatusUpdateNotifier>();
        builder.Services.AddSingleton<NetworkHealthService>();
        builder.Services.AddSingleton<INetworkHealthService>(sp => sp.GetRequiredService<NetworkHealthService>());
        builder.Services.AddSingleton<NamedPipeServer>();
        builder.Services.AddHostedService<NamedPipeServer>(sp => sp.GetRequiredService<NamedPipeServer>());
        builder.Services.AddHostedService<ImageDealerBackgroundService>();
        builder.Services.AddHostedService<ImageUploadBackgroundService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<NetworkHealthService>());
        builder.Services.AddHostedService<CompressionRetryBackgroundService>();
        builder.Services.AddHostedService<UploadStagingRetryBackgroundService>();

        if (builder.Configuration.GetValue<bool>("Testing:Enabled"))
        {
            builder.Services.AddHostedService<TestImagesBackgroundService>();
        }

        // Build and run the host
        var host = builder.Build();
        HostServices = host.Services;

        var options = host.Services.GetRequiredService<ImageDealerConfiguration>();
        GlobalExceptionLogging.Wire(baseDir == "" ? AppContext.BaseDirectory : baseDir, options.UnhandledLogFileName);

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

        host.Run();
    }
}
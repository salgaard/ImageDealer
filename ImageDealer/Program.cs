using ImageDealer.Handlers;
using ImageDealer.Helpers;
using ImageDealer.Logging;
using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using ImageDealer.Monitoring;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using System.Reflection;

#pragma warning disable CA1416

// for testing purposes only, to rename images in /incoming_saved folder to match the expected format for processing
//ImageDealerRenamer.RenameImages();
//return;

var builder = Host.CreateApplicationBuilder(args);

// Windows Service configuration
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ImageDealer Service";
});
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(30);
});

// Persistent Performance Logging
builder.Services.AddKeyedSingleton("compression", new FileLogger("logs/compression.log"));
builder.Services.AddKeyedSingleton("upload", new FileLogger("logs/upload.log"));
builder.Services.AddKeyedSingleton("metrics", new FileLogger("logs/system_metrics.log"));

// Configurations
builder.Services.Configure<TestingConfiguration>(
    builder.Configuration.GetSection(TestingConfiguration.SectionName));
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TestingConfiguration>>().Value);

var secrets = KeycloakSecretsLoader.Load(builder.Configuration["KeycloakSecretsFilePath"]!);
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
        client.BaseAddress = builder.Configuration.GetValue<bool>("Testing:Enabled") && builder.Configuration.GetValue<bool>("Testing:TestPC:Enabled")
        ? new Uri(builder.Configuration["Testing:TestPC:KeycloakBaseAddress"]!)
        : new Uri(builder.Configuration["Keycloak:BaseAddress"]!);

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
        client.BaseAddress = builder.Configuration.GetValue<bool>("Testing:Enabled") && builder.Configuration.GetValue<bool>("Testing:TestPC:Enabled")
        ? new Uri(builder.Configuration["Testing:TestPC:ApiBaseAddress"] + builder.Configuration["Api:S3UrlEndpoint"])
        : new Uri(builder.Configuration["Api:BaseAddress"] + builder.Configuration["Api:S3UrlEndpoint"]);

        client.Timeout = TimeSpan.FromSeconds(30);
    });

builder.Services.AddHttpClient<IProductImageUpdateService, ProductImageUpdateService>()
    .AddHttpMessageHandler<KeycloakTokenHandler>()
    .ConfigureHttpClient(client =>
    {
        client.BaseAddress = builder.Configuration.GetValue<bool>("Testing:Enabled") && builder.Configuration.GetValue<bool>("Testing:TestPC:Enabled")
        ? new Uri(builder.Configuration["Testing:TestPC:ApiBaseAddress"] + builder.Configuration["Api:ProductsEndpoint"])
        : new Uri(builder.Configuration["Api:BaseAddress"] + builder.Configuration["Api:ProductsEndpoint"]);

        client.Timeout = TimeSpan.FromSeconds(30);
    });

builder.Services.AddHttpClient<IS3UploadService, S3UploadService>()
    .ConfigureHttpClient(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(30);
    });

builder.Services.AddSingleton<IImageCompressionService, ImageCompressionService>();
builder.Services.AddSingleton<IFileProcessorService, FileProcessorService>();
builder.Services.AddSingleton<ProcessingControllerService>();
builder.Services.AddSingleton<StatusUpdateNotifier>();
builder.Services.AddSingleton<NamedPipeServer>();
builder.Services.AddHostedService<NamedPipeServer>(sp => sp.GetRequiredService<NamedPipeServer>());
builder.Services.AddHostedService<ImageDealerBackgroundService>();
builder.Services.AddHostedService<ImageUploadBackgroundService>();

if (builder.Configuration.GetValue<bool>("Testing:Enabled"))
{
    builder.Services.AddHostedService<TestImagesBackgroundService>();
}

// Build and run the host
var host = builder.Build();

host.Run();
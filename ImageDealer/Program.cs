using ImageDealer.Handlers;
using ImageDealer.Helpers;
using ImageDealer.Logging;
using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using System.Reflection;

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

// Logging
var logPath = Path.Combine(AppContext.BaseDirectory, "logs", "performance_test.log");
builder.Services.AddSingleton(new FileLogger(logPath));

// Keycloak Configuration
var secrets = KeycloakSecretsLoader.Load(builder.Configuration["KeycloakSecretsFilePath"]!);
builder.Services.Configure<KeycloakConfiguration>(configuration =>
{
    builder.Configuration.GetSection(KeycloakConfiguration.SectionName).Bind(configuration);

    configuration.Username = secrets.Username;
    configuration.Password = secrets.Password;
});
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<KeycloakConfiguration>>().Value);

// Api Configuration
builder.Services.Configure<ApiConfiguration>(
    builder.Configuration.GetSection(ApiConfiguration.SectionName));
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ApiConfiguration>>().Value);

// ImageDealer Configuration
builder.Services.Configure<ImageDealerConfiguration>(
    builder.Configuration.GetSection(ImageDealerConfiguration.SectionName));
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerConfiguration>>().Value);

// Services and Handlers
builder.Services.AddSingleton<IKeycloakService, KeycloakService>();
builder.Services.AddSingleton<IKeycloakTokenCache, KeycloakTokenCache>();

bool isTestingImageDealerOnly = builder.Configuration.GetValue<bool>("Testing:Enabled") &&
                                builder.Configuration.GetValue<bool>("Testing:OnlyImageDealer");
if (!isTestingImageDealerOnly)
{
    builder.Services.AddHostedService<KeycloakTokenRefreshService>();
}

builder.Services.AddTransient<KeycloakTokenHandler>();
builder.Services.AddHttpClient<IS3UrlService, S3UrlService>()
    .AddHttpMessageHandler<KeycloakTokenHandler>()
    .ConfigureHttpClient(client =>
    {
        client.BaseAddress = new Uri(builder.Configuration["Api:BaseAddress"] + builder.Configuration["Api:S3UrlEndpoint"]);
        client.Timeout = TimeSpan.FromSeconds(30);
    });

builder.Services.AddHttpClient<IProductImageUpdateService, ProductImageUpdateService>()
    .AddHttpMessageHandler<KeycloakTokenHandler>()
    .ConfigureHttpClient(client =>
    {
        client.BaseAddress = new Uri(builder.Configuration["Api:BaseAddress"] + builder.Configuration["Api:ProductsEndpoint"]);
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

// Conditional registration of the test images background service
if (builder.Configuration.GetValue<bool>("Testing:Enabled"))
{
    builder.Services.AddHostedService<TestImagesBackgroundService>();
}

// Build and run the host
var host = builder.Build();

host.Run();
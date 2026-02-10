using ImageDealer.Handlers;
using ImageDealer.Helpers;
using ImageDealer.Logging;
using ImageDealer.Models;
using ImageDealer.Models.Keycloak;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using System.Reflection;

var builder = Host.CreateApplicationBuilder(args);

// Windows Service
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ImageDealer Service";
});
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(30);
});

// Keycloak
var secrets = KeycloakSecretsLoader.Load(builder.Configuration["KeycloakSecretsFilePath"]);
builder.Services.Configure<KeycloakOptions>(options =>
{
    builder.Configuration.GetSection(KeycloakOptions.SectionName).Bind(options);

    options.Username = secrets.Username;
    options.Password = secrets.Password;
});
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<KeycloakOptions>>().Value);
builder.Services.AddSingleton<IKeycloakService, KeycloakService>();
builder.Services.AddSingleton<IKeycloakTokenCache, KeycloakTokenCache>();
builder.Services.AddHostedService<KeycloakTokenRefreshService>();

// Logging
var logPath = Path.Combine(AppContext.BaseDirectory, "logs", "performance_test.log");
builder.Services.AddSingleton(new FileLogger(logPath));

// ImageDealer Options
builder.Services.Configure<ImageDealerOptions>(
    builder.Configuration.GetSection(ImageDealerOptions.SectionName));
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerOptions>>().Value);

// Services
builder.Services.AddTransient<TokenHandler>();
builder.Services.AddHttpClient<IS3PresignedUrlService, S3PresignedUrlService>()
    .AddHttpMessageHandler<TokenHandler>()
    .ConfigureHttpClient(client =>
    {
        client.BaseAddress = new Uri(builder.Configuration["ApiUrl"]);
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

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
var options = host.Services.GetRequiredService<ImageDealerOptions>();
logger.LogInformation("ImageDealer Server starting");
logger.LogInformation("Named Pipe: {PipeName}", options.NamedPipeName);

host.Run();
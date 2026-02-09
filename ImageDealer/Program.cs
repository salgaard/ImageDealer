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
builder.Services.Configure<Options>(
    builder.Configuration.GetSection(Options.SectionName));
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
builder.Services.AddSingleton<IImageCompressionService, ImageCompressionService>();
builder.Services.AddHttpClient<IS3UploadService, S3UploadService>();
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
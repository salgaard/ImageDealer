using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Logging;
using ImageDealer.Services.BackgroundServices;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton(new FileLogger("logs/performance_test.log"));

builder.Services.Configure<ImageDealerOptions>(
    builder.Configuration.GetSection(ImageDealerOptions.SectionName));

builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerOptions>>().Value);

builder.Services.AddSingleton<IImageCompressionService, ImageCompressionService>();
builder.Services.AddHttpClient<IS3UploadService, S3UploadService>();
builder.Services.AddSingleton<IFileProcessorService, FileProcessorService>();
builder.Services.AddSingleton<ProcessingControllerService>();

builder.Services.AddSingleton<NamedPipeServer>();
builder.Services.AddHostedService<NamedPipeServer>(sp => sp.GetRequiredService<NamedPipeServer>());

builder.Services.AddHostedService<ImageDealerBackgroundService>();

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
var options = host.Services.GetRequiredService<ImageDealerOptions>();

logger.LogInformation("ImageDealer Server starting");
logger.LogInformation("Named Pipe: {PipeName}", options.NamedPipeName);

host.Run();
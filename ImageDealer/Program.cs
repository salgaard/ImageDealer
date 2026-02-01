using ImageDealer;
using System;
using ImageDealer.Models;
using ImageDealer.Services;
using ImageDealer.Services.BackgroundServices;
using ImageDealer.Logging;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton(new FileLogger("logs/performance_test.log"));

builder.Services.Configure<ImageDealerOptions>(
    builder.Configuration.GetSection(ImageDealerOptions.SectionName));
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerOptions>>().Value);

builder.Services.AddSingleton<IImageCompressionService, ImageCompressionService>();
builder.Services.AddHttpClient<IS3UploadService, S3UploadService>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddSingleton<IFileProcessorService, FileProcessorService>();

builder.Services.AddSingleton(new SemaphoreSlim(1, 1));

builder.Services.AddSingleton<ProcessingController>();

builder.Services.AddHostedService<ImageDealerBackgroundService>();

builder.Services.AddHostedService<NamedPipeServer>();

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
var options = host.Services.GetRequiredService<ImageDealerOptions>();

logger.LogInformation("ImageDealer Server starting");
logger.LogInformation("Named Pipe: {PipeName}", options.NamedPipeName);


var version = NetVips.NetVips.Version(0);
Console.WriteLine($"libvips version: {version}");
try
{
    var introspect = NetVips.Introspect.Get("jxlsave");
    Console.WriteLine("JPEG-XL save IS supported");
}
catch
{
    Console.WriteLine("JPEG-XL save NOT supported");
}

host.Run();
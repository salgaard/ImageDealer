using ImageDealer;
using ImageDealer.Models;
using ImageDealer.Services;

var builder = Host.CreateApplicationBuilder(args);

// Configure options
builder.Services.Configure<ImageDealerOptions>(
    builder.Configuration.GetSection(ImageDealerOptions.SectionName));
builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ImageDealerOptions>>().Value);

// Register services
builder.Services.AddSingleton<IImageCompressionService, ImageCompressionService>();
builder.Services.AddHttpClient<IS3UploadService, S3UploadService>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddSingleton<IFileProcessorService, FileProcessorService>();

// single semaphore to coordinate manual triggers + worker
builder.Services.AddSingleton(new SemaphoreSlim(1, 1));

// processing controller (toggle automatic processing)
builder.Services.AddSingleton<ProcessingController>();

// Register worker and named pipe hosted service
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<NamedPipeHostedService>();

var host = builder.Build();
host.Run();

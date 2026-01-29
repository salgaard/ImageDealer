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
    // Configure HttpClient timeout
    client.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddSingleton<IFileProcessorService, FileProcessorService>();
builder.Services.AddSingleton<INamedPipeService, NamedPipeService>();

// Register worker
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();

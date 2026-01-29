using Amazon.S3;
using S3UrlServer.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddOpenApi();

// Configure S3 client for rustfs/MinIO
builder.Services.AddSingleton<IAmazonS3>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var endpoint = config["S3:Endpoint"] ?? "http://localhost:9000";
    var accessKey = config["S3:AccessKey"] ?? "minioadmin";
    var secretKey = config["S3:SecretKey"] ?? "minioadmin";
    var useHttp = endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    var s3Config = new AmazonS3Config
    {
        ServiceURL = endpoint,
        ForcePathStyle = true, // Required for MinIO/rustfs
        UseHttp = useHttp
    };

    return new AmazonS3Client(accessKey, secretKey, s3Config);
});

// Register S3 service
builder.Services.AddSingleton<IS3Service, S3Service>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();

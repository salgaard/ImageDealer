using Amazon.S3;
using S3UrlServer.Services;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        // Use reflection-based serialization for the whole app
        opts.JsonSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { } // optional, no modifiers
        };
    });
builder.Services.AddOpenApi();

// Configure S3 client for RustFS / MinIO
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
        ForcePathStyle = true,
        UseHttp = useHttp
    };

    var client = new AmazonS3Client(accessKey, secretKey, s3Config);

    // Ensure bucket exists
    var bucketName = config["S3:BucketName"];
    if (!string.IsNullOrWhiteSpace(bucketName))
    {
        try
        {
            // Attempt to get bucket location; throws if bucket doesn't exist
            client.GetBucketLocationAsync(bucketName).GetAwaiter().GetResult();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Bucket does not exist → create it
            client.PutBucketAsync(bucketName).GetAwaiter().GetResult();
        }
    }

    return client;
});

// Force invariant culture globally
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;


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
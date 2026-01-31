using Amazon.S3;
using S3UrlServer.Services;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { }
        };
    });
builder.Services.AddOpenApi();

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

    var bucketName = config["S3:BucketName"];
    if (!string.IsNullOrWhiteSpace(bucketName))
    {
        try
        {
            client.GetBucketLocationAsync(bucketName).GetAwaiter().GetResult();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            client.PutBucketAsync(bucketName).GetAwaiter().GetResult();
        }
    }

    return client;
});

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

builder.Services.AddSingleton<IS3Service, S3Service>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();
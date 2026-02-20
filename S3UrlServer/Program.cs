using Amazon.S3;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using S3UrlServer.Handlers;
using S3UrlServer.Services;
using Shared.Serialization;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddTransient<IClaimsTransformation, JwtClaimsTransformer>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        var jwtSettings = builder.Configuration.GetSection("JwtSettings");

        options.Authority = jwtSettings["Authority"];
        options.Audience = jwtSettings["Audience"];
        options.MetadataAddress = jwtSettings["MetadataAddress"]!;
        options.RequireHttpsMetadata = jwtSettings.GetValue<bool>("RequireHttpsMetadata");

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.Zero
        };

        options.MapInboundClaims = false;
    });

builder.Services.AddAuthorization();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, SharedJsonSerializerContext.Default);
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

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITokenAccessor, TokenAccessor>();
builder.Services.AddScoped<IUserContext, UserContext>();

builder.Services.AddTransient<KeycloakTokenHandler>();
builder.Services.AddHttpClient<IHasuraService, HasuraService>()
    .AddHttpMessageHandler<KeycloakTokenHandler>()
    .ConfigureHttpClient(client =>
    {
        client.BaseAddress = new Uri(builder.Configuration["Hasura:Endpoint"]!);
        client.Timeout = TimeSpan.FromSeconds(30);
    });
builder.Services.AddScoped<IProductImageService, ProductImageService>();

builder.Services.AddSingleton<IS3Service, S3Service>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (!app.Environment.IsDevelopment())
{
    //app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
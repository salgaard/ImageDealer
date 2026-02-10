using Amazon.S3;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using S3UrlServer.Models;
using S3UrlServer.Services;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = "http://localhost:8081/realms/hasura";
        options.Audience = "account";
        options.RequireHttpsMetadata = false; // For DEV
        options.MetadataAddress = "http://localhost:8081/realms/hasura/.well-known/openid-configuration";

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "http://localhost:8081/realms/hasura",
            ValidateAudience = true,
            ValidAudience = "account",
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true
        };

        options.Events = new JwtBearerEvents
        {
            OnAuthenticationFailed = context =>
            {
                Console.WriteLine($"Auth Failed: {context.Exception.Message}");
                return Task.CompletedTask;
            },

            OnTokenValidated = context =>
            {
                var user = context.Principal;
                if (user == null) return Task.CompletedTask;

                var identity = user.Identity as ClaimsIdentity;
                var hasuraClaimValue = user.FindFirst("https://hasura.io/jwt/claims")?.Value;

                if (!string.IsNullOrEmpty(hasuraClaimValue))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(hasuraClaimValue);
                        var root = doc.RootElement;

                        var lineId = root.GetProperty("x-hasura-production-line-id").GetString();
                        var custId = root.GetProperty("x-hasura-customer-id").GetString();

                        if (!string.IsNullOrEmpty(lineId))
                            identity?.AddClaim(new Claim("production_line_id", lineId));

                        if (!string.IsNullOrEmpty(custId))
                            identity?.AddClaim(new Claim("customer_id", custId));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to parse Hasura claims: {ex.Message}");
                    }
                }

                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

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

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IUserContext, UserContext>();
builder.Services.AddSingleton<IS3Service, S3Service>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers().RequireAuthorization();

app.Run();
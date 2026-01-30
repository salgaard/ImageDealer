using Amazon.S3;
using Amazon.S3.Model;
using S3UrlServer.DTO;

namespace S3UrlServer.Services;

public interface IS3Service
{
    S3PresignedPost CreateFolderUploadPost(
        string customerId,
        string lineId,
        TimeSpan validFor,
        long maxFileSizeBytes);
}

public sealed class S3Service : IS3Service
{
    private readonly IAmazonS3 _s3;
    private readonly string _bucketName;

    public S3Service(IAmazonS3 s3, IConfiguration config)
    {
        _s3 = s3;
        _bucketName = config["S3:BucketName"]
            ?? throw new InvalidOperationException("S3 bucket not configured");
    }

    public S3PresignedPost CreateFolderUploadPost(
        string customerId,
        string lineId,
        TimeSpan validFor,
        long maxFileSizeBytes)
    {
        // Prefix for folder
        var prefix = $"{customerId}/{lineId}/";

        var request = new CreatePresignedPostRequest
        {
            BucketName = _bucketName,
            // ${filename} allows client to upload multiple files with original name
            Key = $"{prefix}${{filename}}",
            Expires = DateTime.UtcNow.Add(validFor)
        };

        request.Conditions.Add(new StartsWithCondition("$key", prefix));
        request.Conditions.Add(new StartsWithCondition("$Content-Type", "image/"));
        request.Conditions.Add(new ContentLengthRangeCondition(0, maxFileSizeBytes));

        var response = _s3.CreatePresignedPost(request);

        return new S3PresignedPost
        {
            Url = response.Url,
            Fields = response.Fields,
            ExpiresAtUtc = request.Expires.Value
        };
    }
}

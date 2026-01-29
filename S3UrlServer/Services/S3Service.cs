using Amazon.S3;
using Amazon.S3.Model;
using S3UrlServer.DTO;

namespace S3UrlServer.Services
{
    public interface IS3Service
    {
        S3PresignedPost CreateFolderUploadPost(
            string customerId,
            string lineId,
            string programId,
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
            string programId,
            TimeSpan validFor,
            long maxFileSizeBytes)
        {
            var prefix = $"{customerId}/{lineId}/{programId}/";

            var request = new CreatePresignedPostRequest
            {
                BucketName = _bucketName,
                KeyPrefix = prefix,
                Expires = DateTime.UtcNow.Add(validFor)
            };

            // Limit file size
            request.Conditions.Add(
                new PresignedPostCondition(
                    PresignedPostConditionType.ContentLengthRange,
                    0,
                    maxFileSizeBytes));

            // Restrict to images only - allow any image/* content type
            request.Conditions.Add(
                new PresignedPostCondition(
                    PresignedPostConditionType.StartsWith,
                    "$Content-Type",
                    "image/"));

            var response = _s3.CreatePresignedPost(request);

            return new S3PresignedPost
            {
                Url = response.Url,
                Fields = response.Fields,
                ExpiresAtUtc = request.Expires
            };
        }
    }


}

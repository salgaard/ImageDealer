using S3UrlServer.Models;

namespace S3UrlServer.Helpers
{
    public static class ImageHelper
    {
        public static List<ExtractedImageInfo> ExtractImageInfo(List<string> imageS3FilePaths)
        {
            var extractedImages = new List<ExtractedImageInfo>();

            foreach (var filePath in imageS3FilePaths)
            {
                var extracted = TryExtractImageInfo(filePath);
                if (extracted != null)
                {
                    extractedImages.Add(extracted);
                }
            }

            return extractedImages;
        }

        private static ExtractedImageInfo? TryExtractImageInfo(string filePath)
        {
            try
            {
                var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);
                var parts = fileNameWithoutExtension.Split('_');

                if (parts.Length < 6)
                    return null;

                var rawTimestamp = $"{parts[0]}_{parts[1]}_{parts[2]}_{parts[3]}";
                var validIsoTimestamp = rawTimestamp.Replace("p", "+").Replace("_", ":");

                if (!DateTimeOffset.TryParse(validIsoTimestamp, out _))
                    return null;

                return new ExtractedImageInfo
                {
                    Timestamp = validIsoTimestamp,
                    LaneId = parts[4],
                    CavityId = parts[5],
                    OriginalFileName = Path.GetFileName(filePath),
                    S3Url = filePath
                };
            }
            catch
            {
                return null;
            }
        }

        public static List<GroupedImageInfo> GroupImagesByTimeLaneCavity(
            this List<ExtractedImageInfo> extractedImagesInfos)
        {
            return extractedImagesInfos
                .GroupBy(info => new { info.Timestamp, info.LaneId, info.CavityId })
                .Select(group => new GroupedImageInfo
                {
                    Timestamp = group.Key.Timestamp,
                    LaneId = group.Key.LaneId,
                    CavityId = group.Key.CavityId,
                    S3Urls = group.Select(info => info.S3Url).ToList()
                })
                .ToList();
        }
    }
}
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Helpers;

/// <summary>
/// Parses the new incoming image filename format:
/// date_hourminutesecond_millisecond_errortype_id_cameraorentation.bmp
/// Where date=YYYYMMDD, hourminutesecond=HHMMSS, millisecond=3 digits.
/// </summary>
public static class NewImageFilenameParser
{
    /// <summary>
    /// Tries to parse the filename and extract timestamp (S3-safe format) and camera orientation.
    /// Returns null if parsing fails.
    /// </summary>
    /// <param name="fileName">The filename to parse (e.g. date_hourminutesecond_millisecond_errortype_id_cameraorentation.bmp).</param>
    /// <param name="logger">Optional logger for diagnostic output when parsing fails (e.g. invalid date).</param>
    public static (string TimestampForS3Key, string CameraOrientation)? TryParse(string fileName, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrEmpty(nameWithoutExt))
            return null;

        var parts = nameWithoutExt.Split('_');
        if (parts.Length < 6)
            return null;

        // Format: date_hourminutesecond_millisecond_errortype_id_cameraorentation
        // date = YYYYMMDD, hourminutesecond = HHMMSS, millisecond = 3 digits
        // cameraorientation = last part. Timestamp is converted to S3-safe format (colons→underscores, +→p).
        var datePart = parts[0];
        var hourMinSecPart = parts[1];
        var millisecondPart = parts[2];

        if (datePart.Length != 8 || hourMinSecPart.Length != 6 || millisecondPart.Length != 3)
            return null;

        if (!int.TryParse(datePart[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(datePart.Substring(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var month) ||
            !int.TryParse(datePart.Substring(6, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var day) ||
            !int.TryParse(hourMinSecPart[..2], NumberStyles.None, CultureInfo.InvariantCulture, out var hour) ||
            !int.TryParse(hourMinSecPart.Substring(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var minute) ||
            !int.TryParse(hourMinSecPart.Substring(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var second) ||
            !int.TryParse(millisecondPart, NumberStyles.None, CultureInfo.InvariantCulture, out var millisecond))
        {
            return null;
        }

        try
        {
            var dt = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Utc);
            var iso = dt.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) + "+00:00";
            var s3SafeTimestamp = iso.Replace(":", "_").Replace("+", "p");

            var cameraOrientation = parts[^1];
            if (string.IsNullOrEmpty(cameraOrientation))
                cameraOrientation = "unknown";

            return (s3SafeTimestamp, cameraOrientation);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            logger?.LogDebug(ex, "Filename parse failed (invalid date): {FileName}", fileName);
            return null;
        }
    }
}

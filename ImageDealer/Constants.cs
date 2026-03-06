namespace ImageDealer;

/// <summary>
/// Shared constants used across ImageDealer services.
/// </summary>
public static class ImageDealerConstants
{
    /// <summary>
    /// Image file extensions supported for processing (compression, upload, retries).
    /// </summary>
    public static readonly string[] SupportedImageExtensions =
    [
        ".jpg",
        ".jpeg",
        ".png",
        ".bmp",
        ".tiff",
        ".tif"
    ];

    /// <summary>
    /// Image extensions for status display (includes .jxl for compressed output).
    /// </summary>
    public static readonly string[] SupportedImageExtensionsForStatus =
    [
        ".jpg",
        ".jpeg",
        ".png",
        ".bmp",
        ".tiff",
        ".tif",
        ".jxl"
    ];
}

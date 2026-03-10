using ImageDealer.Services;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class ImageCompressionServiceTests
{
    [Fact]
    public async Task CompressToJpegAsync_NullSource_ThrowsArgumentException()
    {
        var service = new ImageCompressionService(NullLogger<ImageCompressionService>.Instance);
        var dest = Path.Combine(Path.GetTempPath(), "dest.jpg");

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CompressToJpegAsync(null!, dest, 70, null, CancellationToken.None));
    }

    [Fact]
    public async Task CompressToJpegAsync_EmptySource_ThrowsArgumentException()
    {
        var service = new ImageCompressionService(NullLogger<ImageCompressionService>.Instance);
        var dest = Path.Combine(Path.GetTempPath(), "dest.jpg");

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CompressToJpegAsync("", dest, 70, null, CancellationToken.None));
    }

    [Fact]
    public async Task CompressToJpegAsync_NullDestination_ThrowsArgumentException()
    {
        var service = new ImageCompressionService(NullLogger<ImageCompressionService>.Instance);
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var source = Path.Combine(basePath, "source.bmp");
        File.WriteAllBytes(source, CreateMinimalBmp());

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CompressToJpegAsync(source, null!, 70, null, CancellationToken.None));
    }

    [Fact]
    public async Task CompressToJpegAsync_EmptyDestination_ThrowsArgumentException()
    {
        var service = new ImageCompressionService(NullLogger<ImageCompressionService>.Instance);
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var source = Path.Combine(basePath, "source.bmp");
        File.WriteAllBytes(source, CreateMinimalBmp());

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CompressToJpegAsync(source, "", 70, null, CancellationToken.None));
    }

    [Fact]
    public async Task CompressToJpegAsync_NonExistentSource_ReturnsFalse()
    {
        var service = new ImageCompressionService(NullLogger<ImageCompressionService>.Instance);
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var source = Path.Combine(basePath, "nonexistent.bmp");
        var dest = Path.Combine(basePath, "dest.jpg");

        var result = await service.CompressToJpegAsync(source, dest, 70, null, CancellationToken.None);

        Assert.False(result);
        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task CompressToJpegAsync_InvalidImageFile_ReturnsFalse()
    {
        var service = new ImageCompressionService(NullLogger<ImageCompressionService>.Instance);
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var source = Path.Combine(basePath, "notanimage.bmp");
        File.WriteAllText(source, "not a valid image");
        var dest = Path.Combine(basePath, "dest.jpg");

        var result = await service.CompressToJpegAsync(source, dest, 70, null, CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task CompressToJpegAsync_WhenCancelled_Throws()
    {
        var service = new ImageCompressionService(NullLogger<ImageCompressionService>.Instance);
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var source = Path.Combine(basePath, "source.bmp");
        File.WriteAllBytes(source, CreateMinimalBmp());
        var dest = Path.Combine(basePath, "dest.jpg");
        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.CompressToJpegAsync(source, dest, 70, null, cts.Token));
    }

    /// <summary>
    /// Creates a minimal valid 1x1 BMP file (54 bytes header + 3 bytes pixel data for 24-bit).
    /// </summary>
    private static byte[] CreateMinimalBmp()
    {
        var width = 1;
        var height = 1;
        var rowSize = ((width * 3 + 3) / 4) * 4;
        var pixelDataSize = rowSize * height;
        var fileSize = 54 + pixelDataSize;

        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);

        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write((uint)fileSize);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((uint)54);

        writer.Write((uint)40);
        writer.Write((int)width);
        writer.Write((int)height);
        writer.Write((ushort)1);
        writer.Write((ushort)24);
        writer.Write((uint)0);
        writer.Write((uint)pixelDataSize);
        writer.Write((int)0);
        writer.Write((int)0);
        writer.Write((uint)0);
        writer.Write((uint)0);

        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);

        return ms.ToArray();
    }
}

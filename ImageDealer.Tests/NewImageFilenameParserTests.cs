using ImageDealer.Helpers;

namespace ImageDealer.Tests;

public class NewImageFilenameParserTests
{
    [Fact]
    public void TryParse_WithValidFormat_ReturnsTimestampAndCameraOrientation()
    {
        var result = NewImageFilenameParser.TryParse("20260310_123456_789_ok_0_front.bmp");

        Assert.NotNull(result);
        Assert.Equal("2026-03-10T12_34_56.789p00_00", result.Value.TimestampForS3Key);
        Assert.Equal("front", result.Value.CameraOrientation);
    }

    [Fact]
    public void TryParse_WithValidFormat_ReturnsTimestampWithColonsReplaced()
    {
        var result = NewImageFilenameParser.TryParse("20260101_000000_000_ok_123_unknown.bmp");

        Assert.NotNull(result);
        Assert.Contains("_", result.Value.TimestampForS3Key);
        Assert.Contains("p", result.Value.TimestampForS3Key);
        Assert.DoesNotContain(":", result.Value.TimestampForS3Key);
        Assert.DoesNotContain("+", result.Value.TimestampForS3Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParse_WithNullOrWhiteSpace_ReturnsNull(string? fileName)
    {
        var result = NewImageFilenameParser.TryParse(fileName!);

        Assert.Null(result);
    }

    [Fact]
    public void TryParse_WithEmptyFileNameWithoutExtension_ReturnsNull()
    {
        var result = NewImageFilenameParser.TryParse(".bmp");

        Assert.Null(result);
    }

    [Theory]
    [InlineData("a.bmp")]
    [InlineData("a_b.bmp")]
    [InlineData("a_b_c.bmp")]
    [InlineData("a_b_c_d.bmp")]
    [InlineData("a_b_c_d_e.bmp")]
    public void TryParse_WithTooFewParts_ReturnsNull(string fileName)
    {
        var result = NewImageFilenameParser.TryParse(fileName);

        Assert.Null(result);
    }

    [Fact]
    public void TryParse_WithInvalidDatePartLength_ReturnsNull()
    {
        var result = NewImageFilenameParser.TryParse("2026031_123456_789_ok_0_front.bmp");

        Assert.Null(result);
    }

    [Fact]
    public void TryParse_WithInvalidDate_ReturnsNull()
    {
        var result = NewImageFilenameParser.TryParse("20260230_123456_789_ok_0_front.bmp");

        Assert.Null(result);
    }

    [Fact]
    public void TryParse_WithInvalidDate_InvalidMonth_ReturnsNull()
    {
        var result = NewImageFilenameParser.TryParse("20261301_123456_789_ok_0_front.bmp");

        Assert.Null(result);
    }

    [Fact]
    public void TryParse_WithEmptyCameraOrientation_ReturnsUnknown()
    {
        var result = NewImageFilenameParser.TryParse("20260310_123456_789_ok_0_.bmp");

        Assert.NotNull(result);
        Assert.Equal("unknown", result.Value.CameraOrientation);
    }

    [Fact]
    public void TryParse_WithValidFormat_PngExtension_ReturnsResult()
    {
        var result = NewImageFilenameParser.TryParse("20260310_123456_789_ok_0_front.png");

        Assert.NotNull(result);
        Assert.Equal("front", result.Value.CameraOrientation);
    }
}

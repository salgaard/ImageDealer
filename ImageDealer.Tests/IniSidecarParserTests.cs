using ImageDealer.Helpers;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImageDealer.Tests;

public class IniSidecarParserTests
{
    [Fact]
    public void TryParse_WithValidIni_ReturnsLaneAndCavity()
    {
        var (path, _) = CreateTempIniFile("""
            [Data\ProductInfo\0003]
            Tag = Lane id
            Value = 2

            [Data\ProductInfo\0004]
            Tag = Cavity id
            Value = 4
            """);

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(2, result.Lane);
        Assert.Equal(4, result.Cavity);
    }

    [Fact]
    public void TryParse_WithLaneMinusOne_NormalizesToZero()
    {
        var (path, _) = CreateTempIniFile("""
            [Data\ProductInfo\0003]
            Tag = Lane id
            Value = -1

            [Data\ProductInfo\0004]
            Tag = Cavity id
            Value = 3
            """);

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(0, result.Lane);
        Assert.Equal(3, result.Cavity);
    }

    [Fact]
    public void TryParse_WithNegativeCavity_ReturnsZero()
    {
        var (path, _) = CreateTempIniFile("""
            [Data\ProductInfo\0003]
            Tag = Lane id
            Value = 1

            [Data\ProductInfo\0004]
            Tag = Cavity id
            Value = -5
            """);

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(1, result.Lane);
        Assert.Equal(0, result.Cavity);
    }

    [Fact]
    public void TryParse_WithMissingFile_ReturnsZeroZero()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "nonexistent.ini");

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(0, result.Lane);
        Assert.Equal(0, result.Cavity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParse_WithNullOrWhiteSpacePath_ReturnsZeroZero(string? path)
    {
        var result = IniSidecarParser.TryParse(path!, NullLogger.Instance);

        Assert.Equal(0, result.Lane);
        Assert.Equal(0, result.Cavity);
    }

    [Fact]
    public void TryParse_WithMalformedIni_ReturnsZeroZero()
    {
        var (path, _) = CreateTempIniFile("not valid ini content {{{");

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(0, result.Lane);
        Assert.Equal(0, result.Cavity);
    }

    [Fact]
    public void TryParse_WithEmptyFile_ReturnsZeroZero()
    {
        var (path, _) = CreateTempIniFile("");

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(0, result.Lane);
        Assert.Equal(0, result.Cavity);
    }

    [Fact]
    public void TryParse_WithNoMatchingTag_ReturnsZeroZero()
    {
        var (path, _) = CreateTempIniFile("""
            [Data\ProductInfo\0003]
            Tag = OtherTag
            Value = 99
            """);

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(0, result.Lane);
        Assert.Equal(0, result.Cavity);
    }

    [Fact]
    public void TryParse_WithInvalidValue_ReturnsZero()
    {
        var (path, _) = CreateTempIniFile("""
            [Data\ProductInfo\0003]
            Tag = Lane id
            Value = not_a_number
            """);

        var result = IniSidecarParser.TryParse(path, NullLogger.Instance);

        Assert.Equal(0, result.Lane);
    }

    [Fact]
    public void TryParse_WithNullLogger_DoesNotThrow()
    {
        var (path, _) = CreateTempIniFile("""
            [Data\ProductInfo\0003]
            Tag = Lane id
            Value = 1
            """);

        var result = IniSidecarParser.TryParse(path, null);

        Assert.Equal(1, result.Lane);
    }

    private static (string path, string basePath) CreateTempIniFile(string content)
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "sidecar.ini");
        File.WriteAllText(path, content);
        return (path, basePath);
    }
}

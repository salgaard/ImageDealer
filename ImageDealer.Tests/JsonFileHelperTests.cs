using ImageDealer.Helpers;
using ImageDealer.Tests.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Serialization;
using System.Text;
using System.Text.Json;

namespace ImageDealer.Tests;

public class JsonFileHelperTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public async Task TryReadJsonAsync_WhenFileExists_ReturnsParsedContent()
    {
        var (path, _) = CreateTempFile("""["key1","key2"]""");

        var result = await JsonFileHelper.TryReadJsonAsync(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            NullLogger.Instance,
            CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Contains("key1", result);
        Assert.Contains("key2", result);
    }

    [Fact]
    public async Task TryReadJsonAsync_WhenFileDoesNotExist_ReturnsEmpty()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "nonexistent.json");

        var result = await JsonFileHelper.TryReadJsonAsync(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            NullLogger.Instance,
            CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task TryReadJsonAsync_WhenFileHasInvalidJson_ReturnsEmptyAndDoesNotThrow()
    {
        var (path, _) = CreateTempFile("not valid json {{{");

        var result = await JsonFileHelper.TryReadJsonAsync(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            NullLogger.Instance,
            CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task TryReadJsonAsync_WhenFileCorrupted_WithRepair_CreatesBackupAndResetsFile()
    {
        var (path, basePath) = CreateTempFile("corrupt {{{");

        var result = await JsonFileHelper.TryReadJsonAsync(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            NullLogger.Instance,
            CancellationToken.None,
            repairWithContent: "[]");

        Assert.Empty(result);

        var backupFiles = Directory.GetFiles(basePath, "*.corrupt.*");
        Assert.Single(backupFiles);

        var repairedContent = await File.ReadAllTextAsync(path, Utf8NoBom);
        Assert.Equal("[]", repairedContent);
    }

    [Fact]
    public async Task ReadJsonWithEncodingFallbackAsync_WhenFileHasBOM_StripsAndParses()
    {
        var (path, _) = CreateTempFileWithBom("""["x","y"]""");

        var json = await JsonFileHelper.ReadJsonWithEncodingFallbackAsync(path);
        var result = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];
        Assert.Equal(2, result.Count);
        Assert.Contains("x", result);
        Assert.Contains("y", result);
    }

    [Fact]
    public async Task ReadJsonWithEncodingFallbackAsync_WhenFileIsUtf16LE_Parses()
    {
        var (path, _) = CreateTempFileWithEncoding("""["a","b"]""", Encoding.Unicode);

        var json = await JsonFileHelper.ReadJsonWithEncodingFallbackAsync(path);
        var result = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public async Task ReadJsonWithEncodingFallbackAsync_WhenFileIsUtf16BE_Parses()
    {
        var (path, _) = CreateTempFileWithEncoding("""["a","b"]""", Encoding.BigEndianUnicode);

        var json = await JsonFileHelper.ReadJsonWithEncodingFallbackAsync(path);
        var result = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public async Task ReadJsonWithEncodingFallbackAsync_WhenFileEmpty_ReturnsEmptyArray()
    {
        var (path, _) = CreateTempFile("");

        var json = await JsonFileHelper.ReadJsonWithEncodingFallbackAsync(path);
        Assert.Equal("[]", json);
    }

    [Fact]
    public async Task WriteJsonAtomicAsync_WritesFileCorrectly()
    {
        var (path, _) = CreateTempDir();
        var targetPath = Path.Combine(path, "output.json");
        var content = """["written","atomically"]""";

        await JsonFileHelper.WriteJsonAtomicAsync(targetPath, content);

        Assert.True(File.Exists(targetPath));
        Assert.False(File.Exists(targetPath + ".tmp"));
        var read = await File.ReadAllTextAsync(targetPath, Utf8NoBom);
        Assert.Equal(content, read);
    }

    [Fact]
    public async Task WriteJsonAtomicAsync_OverwritesExistingFile()
    {
        var (dirPath, _) = CreateTempDir();
        var targetPath = Path.Combine(dirPath, "output.json");
        await File.WriteAllTextAsync(targetPath, """["old"]""", Utf8NoBom);

        await JsonFileHelper.WriteJsonAtomicAsync(targetPath, """["new"]""");

        var read = await File.ReadAllTextAsync(targetPath, Utf8NoBom);
        Assert.Equal("""["new"]""", read);
    }

    [Fact]
    public void ReadJsonWithEncodingFallback_WhenFileExists_ReturnsParsedContent()
    {
        var (path, _) = CreateTempFile("""["sync1","sync2"]""");

        var json = JsonFileHelper.ReadJsonWithEncodingFallback(path);
        var result = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];

        Assert.Equal(2, result.Count);
        Assert.Contains("sync1", result);
        Assert.Contains("sync2", result);
    }

    [Fact]
    public void ReadJsonWithEncodingFallback_WhenFileEmpty_ReturnsEmptyArray()
    {
        var (path, _) = CreateTempFile("");

        var json = JsonFileHelper.ReadJsonWithEncodingFallback(path);

        Assert.Equal("[]", json);
    }

    [Fact]
    public void ReadJsonWithEncodingFallback_WhenFileUtf16_Parses()
    {
        var (path, _) = CreateTempFileWithEncoding("""["a","b"]""", Encoding.Unicode);

        var json = JsonFileHelper.ReadJsonWithEncodingFallback(path);
        var result = JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [];

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void TryReadJson_WhenFileExists_ReturnsParsedContent()
    {
        var (path, _) = CreateTempFile("""["sync1","sync2"]""");

        var result = JsonFileHelper.TryReadJson(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            NullLogger.Instance);

        Assert.Equal(2, result.Count);
        Assert.Contains("sync1", result);
        Assert.Contains("sync2", result);
    }

    [Fact]
    public void TryReadJson_WhenFileDoesNotExist_ReturnsEmpty()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "nonexistent.json");

        var result = JsonFileHelper.TryReadJson(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            NullLogger.Instance);

        Assert.Empty(result);
    }

    [Fact]
    public async Task TryReadJsonAsync_WhenIOException_ReturnsEmptyAndDoesNotThrow()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "locked.json");
        await File.WriteAllTextAsync(path, """["x"]""", Utf8NoBom);

        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await JsonFileHelper.TryReadJsonAsync(
            path,
            json => JsonSerializer.Deserialize(json, SharedJsonSerializerContext.Default.ListString) ?? [],
            () => new List<string>(),
            NullLogger.Instance,
            CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task WriteJsonAtomicAsync_WhenTargetExists_OverwritesAndCleansTemp()
    {
        var (dirPath, _) = CreateTempDir();
        var targetPath = Path.Combine(dirPath, "atomic.json");
        await File.WriteAllTextAsync(targetPath, """["old"]""", Utf8NoBom);

        await JsonFileHelper.WriteJsonAtomicAsync(targetPath, """["new"]""");

        Assert.True(File.Exists(targetPath));
        Assert.False(File.Exists(targetPath + ".tmp"));
        var read = await File.ReadAllTextAsync(targetPath, Utf8NoBom);
        Assert.Equal("""["new"]""", read);
    }

    [Fact]
    public async Task RepairCorruptedFileAsync_MovesOriginalToBackupAndWritesDefault()
    {
        var (path, basePath) = CreateTempFile("original corrupt content");

        await JsonFileHelper.RepairCorruptedFileAsync(path, "{}", NullLogger.Instance);

        var backups = Directory.GetFiles(basePath, "*.corrupt.*");
        Assert.Single(backups);
        var backupContent = await File.ReadAllTextAsync(backups[0], Utf8NoBom);
        Assert.Equal("original corrupt content", backupContent);

        var repairedContent = await File.ReadAllTextAsync(path, Utf8NoBom);
        Assert.Equal("{}", repairedContent);
    }

    private static (string Path, string BasePath) CreateTempFile(string content)
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "test.json");
        File.WriteAllText(path, content, Utf8NoBom);
        return (path, basePath);
    }

    private static (string Path, string BasePath) CreateTempFileWithBom(string content)
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "bom.json");
        var bom = Encoding.UTF8.GetPreamble();
        var bytes = bom.Concat(Utf8NoBom.GetBytes(content)).ToArray();
        File.WriteAllBytes(path, bytes);
        return (path, basePath);
    }

    private static (string Path, string BasePath) CreateTempFileWithEncoding(string content, Encoding encoding)
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "encoded.json");
        File.WriteAllText(path, content, encoding);
        return (path, basePath);
    }

    private static (string DirPath, string BasePath) CreateTempDir()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        return (basePath, basePath);
    }
}

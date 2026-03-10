using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ImageDealer.Helpers;

/// <summary>
/// Safe JSON file I/O with encoding fallback, atomic writes, and optional repair on corruption.
/// </summary>
public static class JsonFileHelper
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly Encoding[] Encodings = [Utf8, Encoding.Unicode, Encoding.BigEndianUnicode];

    /// <summary>
    /// Reads file bytes and tries UTF-8, UTF-16 LE, then UTF-16 BE. Returns the decoded string that parses as valid JSON.
    /// </summary>
    public static async Task<string> ReadJsonWithEncodingFallbackAsync(string path, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (bytes.Length == 0)
            return "[]";

        JsonException? lastEx = null;
        foreach (var encoding in Encodings)
        {
            try
            {
                var text = encoding.GetString(bytes);
                if (text.Length > 0 && text[0] == '\uFEFF')
                    text = text[1..];
                using var _ = JsonDocument.Parse(text);
                return text;
            }
            catch (JsonException ex)
            {
                lastEx = ex;
                continue;
            }
        }

        throw lastEx ?? new JsonException($"File could not be parsed as JSON with any supported encoding: {path}");
    }

    /// <summary>
    /// Synchronous variant for StatusBuilder.
    /// </summary>
    public static string ReadJsonWithEncodingFallback(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length == 0)
            return "[]";

        JsonException? lastEx = null;
        foreach (var encoding in Encodings)
        {
            try
            {
                var text = encoding.GetString(bytes);
                if (text.Length > 0 && text[0] == '\uFEFF')
                    text = text[1..];
                using var _ = JsonDocument.Parse(text);
                return text;
            }
            catch (JsonException ex)
            {
                lastEx = ex;
                continue;
            }
        }

        throw lastEx ?? new JsonException($"File could not be parsed as JSON with any supported encoding: {path}");
    }

    /// <summary>
    /// Reads and parses JSON. On JsonException or IOException, logs warning, optionally repairs file, returns emptyFactory().
    /// </summary>
    public static async Task<T> TryReadJsonAsync<T>(
        string path,
        Func<string, T> parse,
        Func<T> emptyFactory,
        ILogger? logger,
        CancellationToken ct,
        string? repairWithContent = null)
    {
        if (!File.Exists(path))
            return emptyFactory();

        try
        {
            var json = await ReadJsonWithEncodingFallbackAsync(path, ct);
            return parse(json);
        }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "Corrupted or invalid JSON in {Path}, treating as empty", path);
            if (repairWithContent is not null)
                await RepairCorruptedFileAsync(path, repairWithContent, logger, ct);
            return emptyFactory();
        }
        catch (IOException ex)
        {
            logger?.LogWarning(ex, "IO error reading JSON from {Path}, treating as empty", path);
            return emptyFactory();
        }
    }

    /// <summary>
    /// Synchronous variant.
    /// </summary>
    public static T TryReadJson<T>(
        string path,
        Func<string, T> parse,
        Func<T> emptyFactory,
        ILogger? logger,
        string? repairWithContent = null)
    {
        if (!File.Exists(path))
            return emptyFactory();

        try
        {
            var json = ReadJsonWithEncodingFallback(path);
            return parse(json);
        }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "Corrupted or invalid JSON in {Path}, treating as empty", path);
            if (repairWithContent is not null)
                RepairCorruptedFile(path, repairWithContent, logger);
            return emptyFactory();
        }
        catch (IOException ex)
        {
            logger?.LogWarning(ex, "IO error reading JSON from {Path}, treating as empty", path);
            return emptyFactory();
        }
    }

    /// <summary>
    /// Writes JSON to a temp file, then atomically moves it to the target path.
    /// </summary>
    public static async Task WriteJsonAtomicAsync(string path, string json, CancellationToken ct = default)
    {
        var tempPath = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, json, Utf8, ct);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
    }

    /// <summary>
    /// Moves corrupt file to a timestamped backup and writes defaultContent.
    /// </summary>
    public static async Task RepairCorruptedFileAsync(string path, string defaultContent, ILogger? logger, CancellationToken ct = default)
    {
        try
        {
            var backupPath = path + ".corrupt." + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            File.Move(path, backupPath);
            await File.WriteAllTextAsync(path, defaultContent, Utf8, ct);
            logger?.LogInformation("Repaired corrupted file {Path}, backup at {Backup}", path, backupPath);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not repair {Path}, will retry on next read", path);
        }
    }

    /// <summary>
    /// Synchronous variant for RepairCorruptedFile.
    /// </summary>
    public static void RepairCorruptedFile(string path, string defaultContent, ILogger? logger)
    {
        try
        {
            var backupPath = path + ".corrupt." + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            File.Move(path, backupPath);
            File.WriteAllText(path, defaultContent, Utf8);
            logger?.LogInformation("Repaired corrupted file {Path}, backup at {Backup}", path, backupPath);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not repair {Path}, will retry on next read", path);
        }
    }
}

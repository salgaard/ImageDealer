using Microsoft.Extensions.Logging;

namespace ImageDealer.Helpers;

/// <summary>
/// Parses .ini sidecar files to extract Lane and Cavity values for product image metadata.
/// Expects format: [Data\ProductInfo\0003] with Tag = Lane id, Value = -1, etc.
/// </summary>
public static class IniSidecarParser
{
    private const string LaneTag = "Lane id";
    private const string CavityTag = "Cavity id";

    /// <summary>
    /// Extracts Lane and Cavity from an .ini file. Returns (0, 0) if file is missing or unparseable.
    /// Lane value -1 is normalized to 0.
    /// </summary>
    public static (int Lane, int Cavity) TryParse(string iniFilePath, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(iniFilePath) || !File.Exists(iniFilePath))
        {
            logger?.LogWarning("Ini sidecar not found or empty path: {Path}", iniFilePath ?? "(null)");
            return (0, 0);
        }

        try
        {
            var sections = ParseIniSections(File.ReadAllLines(iniFilePath));

            var lane = FindIntValue(sections, LaneTag);
            var cavity = FindIntValue(sections, CavityTag);

            if (lane == -1)
                lane = 0;

            return (lane, cavity < 0 ? 0 : cavity);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to parse ini sidecar: {Path}", iniFilePath);
            return (0, 0);
        }
    }

    /// <summary>
    /// Parses INI into sections. Each section is a list of key-value pairs.
    /// Format: [SectionName] followed by Key = Value lines.
    /// </summary>
    private static Dictionary<string, Dictionary<string, string>> ParseIniSections(string[] lines)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        string? currentSection = null;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
                continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                currentSection = trimmed[1..^1].Trim();
                if (!string.IsNullOrEmpty(currentSection) && !sections.ContainsKey(currentSection))
                    sections[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            var eq = trimmed.IndexOf('=');
            if (eq <= 0 || currentSection == null)
                continue;

            var key = trimmed[..eq].Trim();
            var value = trimmed[(eq + 1)..].Trim();
            if (!string.IsNullOrEmpty(key))
                sections[currentSection][key] = value;
        }

        return sections;
    }

    /// <summary>
    /// Finds a section entry where Tag equals the given tagName, then returns Value as int.
    /// Searches all sections (e.g. [Data\ProductInfo\0003], [Data\ProductInfo\0004]).
    /// Structure: each section has Tag= and Value= pairs; we match Tag to tagName (e.g. "Lane id") and return Value parsed as int.
    /// </summary>
    private static int FindIntValue(Dictionary<string, Dictionary<string, string>> sections, string tagName)
    {
        foreach (var section in sections.Values)
        {
            if (section.TryGetValue("Tag", out var tag) && string.Equals(tag, tagName, StringComparison.OrdinalIgnoreCase))
            {
                if (section.TryGetValue("Value", out var valueStr) && int.TryParse(valueStr, out var value))
                    return value;
                return 0;
            }
        }

        return 0;
    }
}

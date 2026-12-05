using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ClarityForge.UI;

/// <summary>A named snapshot of workstation state: enabled chain nodes,
/// node order, parameter overrides, stretch settings, and EQ reference.</summary>
public sealed class ChainPreset
{
    public string Name { get; set; } = "";
    /// <summary>UI node keys that are enabled.</summary>
    public string[] Enabled { get; set; } = Array.Empty<string>();
    /// <summary>Raw Params-tab override text.</summary>
    public string Params { get; set; } = "";
    public bool StretchEnabled { get; set; }
    public string StretchRate { get; set; } = "0.8";
    public string EqRefPath { get; set; } = "";
    /// <summary>UI node keys in chain order.</summary>
    public string[] ChainOrder { get; set; } = Array.Empty<string>();
}

/// <summary>JSON-file preset store under %LOCALAPPDATA%\ClarityForge\presets.</summary>
public static class PresetStore
{
    private static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClarityForge", "presets");

    private static string PathFor(string name) =>
        Path.Combine(Dir, string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".json");

    public static IReadOnlyList<string> List()
    {
        if (!Directory.Exists(Dir)) return Array.Empty<string>();
        return Directory.GetFiles(Dir, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static ChainPreset? Load(string name)
    {
        var p = PathFor(name);
        if (!File.Exists(p)) return null;
        try { return JsonSerializer.Deserialize<ChainPreset>(File.ReadAllText(p)); }
        catch { return null; }
    }

    public static void Save(ChainPreset preset)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(PathFor(preset.Name),
            JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void Delete(string name)
    {
        var p = PathFor(name);
        if (File.Exists(p)) File.Delete(p);
    }
}

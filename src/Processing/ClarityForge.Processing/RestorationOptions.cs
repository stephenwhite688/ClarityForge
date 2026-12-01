using ClarityForge.Processing.Processors;

namespace ClarityForge.Processing;

/// <summary>
/// Configuration for a restoration run. Each processor property is null
/// when that process is disabled; set an options instance to enable it
/// with the given parameters.
/// </summary>
public sealed class RestorationOptions
{
    /// <summary>De-clip settings, or null to skip.</summary>
    public DeclipProcessor? Declip { get; set; }

    /// <summary>De-click settings, or null to skip.</summary>
    public DeclickProcessor? Declick { get; set; }

    /// <summary>De-hum settings, or null to skip.</summary>
    public DehumProcessor? Dehum { get; set; }

    /// <summary>Loudness normalisation settings, or null to skip.</summary>
    public LoudnessNormalizeProcessor? Loudness { get; set; }

    /// <summary>Output file extension (default ".wav" — lossless evidence grade).</summary>
    public string OutputExtension { get; set; } = ".wav";

    /// <summary>Preset: the standard Phase-1 restoration chain.</summary>
    public static RestorationOptions Standard() => new()
    {
        Declip = new DeclipProcessor(),
        Declick = new DeclickProcessor(),
        Dehum = new DehumProcessor(),
        Loudness = new LoudnessNormalizeProcessor(),
    };
}

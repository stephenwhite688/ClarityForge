using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Blind single-channel dereverberation via Weighted Prediction Error
/// (WPE) — removes late room reflections from recordings made at a
/// distance from the source (hallways, interrogation rooms, surveillance
/// mics). Deterministic, CPU-only, no training data.
/// </summary>
/// <remarks>
/// v1 note: the per-channel linear-prediction variant can over-attenuate
/// strongly tonal material; it is most effective on speech-like content.
/// Parameters are exposed for tuning per material.
/// </remarks>
public sealed class DereverbProcessor : IAudioProcessor
{
    /// <summary>STFT size (power of two ≥ 512).</summary>
    public int FftSize { get; set; } = 2048;

    /// <summary>First prediction lag in frames (~30-60 ms at 48 kHz).</summary>
    public int FirstTap { get; set; } = 4;

    /// <summary>Last prediction lag in frames (~300 ms).</summary>
    public int LastTap { get; set; } = 30;

    /// <summary>WPE refinement iterations (3-5 typical).</summary>
    public int Iterations { get; set; } = 3;

    /// <summary>Blend between processed (1.0) and dry input (0.0) — safety
    /// valve for material where dereverb proves too aggressive.</summary>
    public double Amount { get; set; } = 1.0;

    public string Id => "dereverb";
    public string Name => "Dereverb (WPE)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0 || Amount <= 0) return new Dictionary<string, object?>();

        var input = samples.ToArray();
        WpeDereverb.ProcessInterleaved(input, samples, channels, sampleRate,
            FftSize, 0, FirstTap, LastTap, Iterations);

        if (Amount < 1.0)
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (float)(input[i] + (samples[i] - input[i]) * Amount);

        return new Dictionary<string, object?>
        {
            ["algorithm"] = "WPE",
            ["fftSize"] = FftSize,
            ["taps"] = $"{FirstTap}..{LastTap} frames",
            ["iterations"] = Iterations,
            ["amount"] = Amount,
        };
    }
}

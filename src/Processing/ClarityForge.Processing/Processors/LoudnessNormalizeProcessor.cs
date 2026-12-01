using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Normalises integrated loudness to a target LUFS (BS.1770 / EBU R128
/// via the engine's LoudnessMeter) with true-peak ceiling protection.
/// </summary>
public sealed class LoudnessNormalizeProcessor : IAudioProcessor
{
    /// <summary>Target integrated loudness in LUFS.</summary>
    public double TargetLufs { get; set; } = -23.0;

    /// <summary>True-peak ceiling in dBTP — gain is reduced if needed.</summary>
    public double TruePeakCeilingDbTp { get; set; } = -1.0;

    public string Id => "loudnorm";
    public string Name => "Loudness normalise";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        var before = ForensicAnalysis.MeasureLoudness(samples, channels, sampleRate, cancellationToken);
        if (double.IsNaN(before.IntegratedLufs))
        {
            return new Dictionary<string, object?>
            {
                ["applied"] = false,
                ["reason"] = "loudness could not be measured (silent or too short)",
            };
        }

        double gainDb = TargetLufs - before.IntegratedLufs;

        // Headroom: never push true peak above the ceiling.
        double peakDb = double.IsNegativeInfinity(before.TruePeakDbTp)
            ? before.SamplePeakDbfs
            : before.TruePeakDbTp;
        if (double.IsNegativeInfinity(peakDb) || double.IsNaN(peakDb)) peakDb = -120.0;
        double maxGainDb = TruePeakCeilingDbTp - peakDb;
        bool limited = gainDb > maxGainDb;
        double appliedGainDb = Math.Min(gainDb, maxGainDb);
        float gain = (float)Math.Pow(10.0, appliedGainDb / 20.0);

        for (int i = 0; i < samples.Length; i++)
            samples[i] *= gain;

        return new Dictionary<string, object?>
        {
            ["applied"] = true,
            ["targetLufs"] = TargetLufs,
            ["measuredLufsBefore"] = Math.Round(before.IntegratedLufs, 2),
            ["gainDbRequested"] = Math.Round(gainDb, 2),
            ["gainDbApplied"] = Math.Round(appliedGainDb, 2),
            ["truePeakCeilingDbTp"] = TruePeakCeilingDbTp,
            ["limitedByTruePeak"] = limited,
            ["truePeakBeforeDbTp"] = double.IsNegativeInfinity(before.TruePeakDbTp) ? null : Math.Round(before.TruePeakDbTp, 2),
        };
    }
}

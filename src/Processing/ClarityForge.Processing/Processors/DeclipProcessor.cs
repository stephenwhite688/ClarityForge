using System;
using System.Collections.Generic;
using System.Threading;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Detects and repairs clipped samples — runs where the signal sits at
/// or beyond full scale and the waveform has been flattened. Short runs
/// are reconstructed by interpolation; long flat-tops are reported as
/// unrepairable because the original signal is unrecoverable.
/// </summary>
public sealed class DeclipProcessor : IAudioProcessor
{
    /// <summary>Absolute sample level treated as clipped (default 0.999).</summary>
    public double Threshold { get; set; } = 0.999;

    /// <summary>Longest clipped run (in frames) attempted for repair.</summary>
    public int MaxRunSamples { get; set; } = 128;

    public string Id => "declip";
    public string Name => "De-clip";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        int frames = samples.Length / channels;
        float thr = (float)Threshold;
        long clippedSamples = 0;
        int repairedRuns = 0, repairedSamples = 0, skippedRuns = 0;
        int longestRun = 0;

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int i = 0;
            while (i < frames)
            {
                if (MathF.Abs(samples[i * channels + c]) < thr) { i++; continue; }

                int start = i;
                while (i < frames && MathF.Abs(samples[i * channels + c]) >= thr) i++;
                int end = i;
                int len = end - start;
                clippedSamples += len;
                if (len > longestRun) longestRun = len;

                if (len <= MaxRunSamples &&
                    RunRepair.TryRepair(samples, channels, frames, c, start, end,
                        f => MathF.Abs(samples[f * channels + c]) < thr))
                {
                    repairedRuns++;
                    repairedSamples += len;
                }
                else
                {
                    skippedRuns++;
                }
            }
        }

        return new Dictionary<string, object?>
        {
            ["threshold"] = Threshold,
            ["maxRunSamples"] = MaxRunSamples,
            ["clippedSamplesDetected"] = clippedSamples,
            ["longestClippedRunFrames"] = longestRun,
            ["runsRepaired"] = repairedRuns,
            ["samplesRepaired"] = repairedSamples,
            ["runsSkippedUnrepairable"] = skippedRuns,
        };
    }
}

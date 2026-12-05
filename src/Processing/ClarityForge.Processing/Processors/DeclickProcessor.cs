using System;
using System.Collections.Generic;
using System.Threading;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Detects and repairs impulsive clicks and pops — isolated samples that
/// deviate sharply from their local neighbourhood while the surrounding
/// samples stay consistent (the signature of a vinyl crackle, tape
/// splice or digital glitch, as opposed to a musical transient).
/// </summary>
public sealed class DeclickProcessor : IAudioProcessor
{
    /// <summary>
    /// Minimum residual (sample minus local median) in dBFS for a sample
    /// to be considered a click candidate.
    /// </summary>
    public double ThresholdDb { get; set; } = -45.0;

    /// <summary>
    /// Residual must also exceed this multiple of the local spread
    /// (median absolute deviation of the neighbours) — suppresses
    /// detections inside dense, noisy material.
    /// </summary>
    public double SpreadMultiplier { get; set; } = 6.0;

    /// <summary>
    /// Residual must additionally exceed this multiple of the local RMS
    /// (window <see cref="LocalRmsMs"/> centred on the sample). Harmonic
    /// programme content produces neighbour-median residuals proportional
    /// to its own level; real clicks stand far above it. This is the guard
    /// that keeps declick off clean program material.
    /// </summary>
    public double LocalRmsK { get; set; } = 1.5;

    /// <summary>Local RMS window length in milliseconds.</summary>
    public double LocalRmsMs { get; set; } = 10.0;

    /// <summary>Neighbourhood radius on each side (window = 2r+1).</summary>
    public int WindowRadius { get; set; } = 2;

    /// <summary>Longest flagged run repaired as one event.</summary>
    public int MaxRunSamples { get; set; } = 8;

    public string Id => "declick";
    public string Name => "De-click";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        int frames = samples.Length / channels;
        int r = Math.Max(1, WindowRadius);
        float absFloor = (float)Math.Pow(10.0, ThresholdDb / 20.0);
        int rmsHalf = Math.Max(8, (int)(LocalRmsMs * sampleRate / 2000.0));
        long flaggedSamples = 0;
        int repairedRuns = 0, repairedSamples = 0, skippedRuns = 0;

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Prefix sum of squares → O(1) local RMS per sample.
            var pref = new double[frames + 1];
            for (int i = 0; i < frames; i++)
            {
                float v = samples[i * channels + c];
                pref[i + 1] = pref[i] + v * v;
            }

            var flagged = new bool[frames];
            var neighbours = new float[2 * r];
            var deviations = new float[2 * r];

            for (int i = r; i < frames - r; i++)
            {
                int n = 0;
                for (int d = -r; d <= r; d++)
                {
                    if (d == 0) continue;
                    neighbours[n++] = samples[(i + d) * channels + c];
                }

                float med = Median(neighbours, n);
                for (int k = 0; k < n; k++) deviations[k] = MathF.Abs(neighbours[k] - med);
                float spread = Median(deviations, n);

                float resid = MathF.Abs(samples[i * channels + c] - med);
                int lo = Math.Max(0, i - rmsHalf), hi = Math.Min(frames, i + rmsHalf + 1);
                double rms = Math.Sqrt((pref[hi] - pref[lo]) / (hi - lo));
                float threshold = MathF.Max(absFloor,
                    MathF.Max((float)SpreadMultiplier * spread, (float)(LocalRmsK * rms)));
                if (resid > threshold) flagged[i] = true;
            }

            int i2 = r;
            while (i2 < frames - r)
            {
                if (!flagged[i2]) { i2++; continue; }

                int start = i2;
                while (i2 < frames - r && flagged[i2]) i2++;
                int end = i2;
                int len = end - start;
                flaggedSamples += len;

                if (len <= MaxRunSamples &&
                    RunRepair.TryRepair(samples, channels, frames, c, start, end,
                        f => !flagged[f]))
                {
                    repairedRuns++;
                    repairedSamples += len;
                    // Clear flags over the repaired run so later runs anchor correctly.
                    Array.Clear(flagged, start, len);
                }
                else
                {
                    skippedRuns++;
                }
            }
        }

        return new Dictionary<string, object?>
        {
            ["thresholdDb"] = ThresholdDb,
            ["spreadMultiplier"] = SpreadMultiplier,
            ["localRmsK"] = LocalRmsK,
            ["localRmsMs"] = LocalRmsMs,
            ["windowRadius"] = r,
            ["maxRunSamples"] = MaxRunSamples,
            ["clickSamplesDetected"] = flaggedSamples,
            ["runsRepaired"] = repairedRuns,
            ["samplesRepaired"] = repairedSamples,
            ["runsSkipped"] = skippedRuns,
        };
    }

    private static float Median(float[] values, int count)
    {
        var span = values.AsSpan(0, count);
        span.Sort();
        return count % 2 == 1 ? span[count / 2] : (span[count / 2 - 1] + span[count / 2]) * 0.5f;
    }
}

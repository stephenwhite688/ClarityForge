using System;
using System.Threading;
using AudioForge.Analysis;

namespace ClarityForge.Processing;

/// <summary>
/// Shared forensic measurement helpers built on the engine's analysis
/// components: BS.1770 loudness, hum detection, clipping statistics and
/// noise-floor estimation.
/// </summary>
public static class ForensicAnalysis
{
    /// <summary>Feeds interleaved PCM through a BS.1770 LoudnessMeter.</summary>
    public static LoudnessMeter.Report MeasureLoudness(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken = default)
    {
        using var meter = new LoudnessMeter(sampleRate, channels);
        const int chunk = 1 << 16;
        for (int offset = 0; offset < samples.Length; offset += chunk)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(chunk, samples.Length - offset);
            meter.Process(samples.AsSpan(offset, len));
        }
        return meter.Finish();
    }

    /// <summary>Detects mains hum and its harmonics.</summary>
    public static HumDetector.Report DetectHum(float[] samples, int channels, int sampleRate)
        => HumDetector.Analyze(samples, channels, sampleRate, fftSize: 32768);

    /// <summary>Statistics about samples at or above full scale.</summary>
    public sealed class ClipStats
    {
        public long ClippedSamples { get; init; }
        public int LongestRunFrames { get; init; }
        public double ClippedFraction { get; init; }
    }

    /// <summary>Counts clipped samples (|x| &gt;= threshold) per channel.</summary>
    public static ClipStats MeasureClipping(float[] samples, int channels, double threshold = 0.999)
    {
        int frames = samples.Length / channels;
        float thr = (float)threshold;
        long clipped = 0;
        int longest = 0;
        for (int c = 0; c < channels; c++)
        {
            int run = 0;
            for (int i = 0; i < frames; i++)
            {
                if (MathF.Abs(samples[i * channels + c]) >= thr)
                {
                    clipped++;
                    run++;
                    if (run > longest) longest = run;
                }
                else run = 0;
            }
        }
        return new ClipStats
        {
            ClippedSamples = clipped,
            LongestRunFrames = longest,
            ClippedFraction = frames > 0 ? (double)clipped / (frames * channels) : 0,
        };
    }

    /// <summary>Estimates the stationary noise floor (median spectrum level, dBFS).</summary>
    public static double? MeasureNoiseFloorDb(float[] samples, int channels, int sampleRate)
    {
        try
        {
            var report = NoiseFloorEstimator.Analyze(samples, channels, sampleRate);
            return report.NoiseFloorDb;
        }
        catch
        {
            return null;
        }
    }
}

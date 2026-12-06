using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AudioForge.IO;
using AudioForge.IO.Codecs;

namespace ClarityForge.UI.Audio;

/// <summary>
/// Clock-drift compensation for timeline lanes (UI spec part 3 §2).
/// Consumer-device clocks run fast/slow by tens of ppm, stretching or
/// compressing recordings relative to true time. Measured pin deltas
/// give the ratio; a varispeed resample (cubic interpolation, exact
/// double step — integer-rate resamplers can't express ~0.01% drift)
/// retimes the file onto the exhibit's axis.
/// </summary>
public static class DriftCompensator
{
    /// <summary>
    /// Varispeed resample: output[i] = input[i * step] per channel with
    /// Catmull-Rom cubic interpolation. Output frames ≈ inFrames / step.
    /// step = Δt_file / Δt_exhibit (>1 when the file's clock ran fast).
    /// </summary>
    public static float[] Varispeed(float[] src, int channels, double step,
        CancellationToken ct = default)
    {
        if (step <= 0 || double.IsNaN(step) || double.IsInfinity(step))
            throw new ArgumentOutOfRangeException(nameof(step));
        int frames = src.Length / channels;
        if (frames < 4) return (float[])src.Clone();
        long outFrames = Math.Max(1, (long)(frames / step));
        var dst = new float[outFrames * channels];
        for (long i = 0; i < outFrames; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            double pos = i * step;
            long p = (long)Math.Floor(pos);
            double f = pos - p;
            for (int c = 0; c < channels; c++)
            {
                int stride = channels;
                float y0 = src[Math.Max(0, (int)(p - 1)) * stride + c];
                float y1 = src[(int)Math.Min(frames - 1, p) * stride + c];
                float y2 = src[(int)Math.Min(frames - 1, p + 1) * stride + c];
                float y3 = src[(int)Math.Min(frames - 1, p + 2) * stride + c];
                dst[(int)i * stride + c] = Cubic(y0, y1, y2, y3, f);
            }
        }
        return dst;
    }

    private static float Cubic(float p0, float p1, float p2, float p3, double t)
    {
        double t2 = t * t, t3 = t2 * t;
        return (float)(0.5 * ((2 * p1) + (-p0 + p2) * t
            + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2
            + (-p0 + 3 * p1 - 3 * p2 + p3) * t3));
    }

    /// <summary>Drift ratio between two pin pairs:
    /// k = (exhibit Δt) / (file Δt). k &lt; 1 → file ran fast (stretched).</summary>
    public static double DriftRatio(double exhA, double exhB, double fileA, double fileB)
    {
        double dExh = exhB - exhA, dFile = fileB - fileA;
        if (Math.Abs(dFile) < 1e-6 || Math.Abs(dExh) < 1e-6)
            throw new InvalidOperationException("Pin span too small — pick two events further apart");
        return dExh / dFile;
    }

    /// <summary>Writes interleaved float PCM to a 32-bit float WAV.</summary>
    public static async Task<string> WriteWavAsync(string path, float[] samples,
        int sampleRate, int channels, CancellationToken ct = default)
    {
        long cursor = 0;
        long totalFrames = samples.Length / channels;
        var stream = AudioStream.CreateStreaming(sampleRate, channels, totalFrames,
            (dest, count) =>
            {
                long remaining = totalFrames - cursor;
                int frames = (int)Math.Min(count, remaining);
                if (frames <= 0) return 0;
                Array.Copy(samples, (int)(cursor * channels), dest, 0, frames * channels);
                cursor += frames;
                return frames;
            });
        await new WavCodec().WriteAsync(path, stream, null, 32, false,
            DitherMode.Tpdf, ct);
        return path;
    }
}

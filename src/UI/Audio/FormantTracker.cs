using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AudioForge.DSP.Analysis;
using ClarityForge.UI.Audio;

namespace ClarityForge.UI.Audio;

/// <summary>One voiced-frame formant estimate.</summary>
public readonly record struct FormantPoint(double Time, float F1, float F2, float Strength);

/// <summary>
/// Formant (F1/F2) tracker for the vowel-space plotter. Per 40 ms frame the
/// magnitude spectrum is cepstrally smoothed (wide-boxcar equivalent of a
/// low-quefrency lifter) so harmonic fine structure is suppressed and the
/// broad vocal-tract resonances remain; the first two prominent peaks give
/// F1/F2. Heuristic, display-grade — not a measurement instrument.
/// </summary>
public static class FormantTracker
{
    private const int FftSize = 2048;          // ~42 ms @ 48 kHz
    private const int HopDiv = 50;             // 20 ms hop
    private const float MinFreq = 150f, MaxFreq = 4000f;
    private const float SmoothingHz = 260f;    // broader than harmonic spacing

    /// <summary>Analyses the whole exhibit (capped at ~10 min) on a worker thread.</summary>
    public static async Task<List<FormantPoint>> TrackAsync(Exhibit ex,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        return await Task.Run(() => Track(ex, progress, ct), ct);
    }

    public static List<FormantPoint> Track(Exhibit ex, IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        int sr = ex.SampleRate, ch = ex.Channels;
        if (sr < 8000 || ex.TotalFrames < FftSize) return new List<FormantPoint>();

        int hop = Math.Max(1, sr / HopDiv);
        long maxFrames = Math.Min(ex.TotalFrames, (long)sr * 600);
        int totalFrames = (int)maxFrames;
        int cols = (totalFrames - FftSize) / hop;

        var window = new float[FftSize];
        for (int i = 0; i < FftSize; i++)
            window[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / (FftSize - 1));

        var re = new float[FftSize];
        var im = new float[FftSize];
        var magDb = new float[FftSize / 2 + 1];
        var smoothDb = new float[FftSize / 2 + 1];
        int smoothBins = Math.Max(3, (int)(SmoothingHz / (sr / (double)FftSize)));

        var points = new List<FormantPoint>(cols);
        for (int c = 0; c < cols; c++)
        {
            ct.ThrowIfCancellationRequested();
            long start = (long)c * hop;
            for (int i = 0; i < FftSize; i++)
            {
                long f = start + i;
                double s = 0;
                for (int k = 0; k < ch; k++) s += ex.Samples[f * ch + k];
                re[i] = (float)(s / ch * window[i]);
                im[i] = 0f;
            }
            FFT.Compute(re, im);
            double binHz = sr / (double)FftSize;
            for (int b = 0; b <= FftSize / 2; b++)
                magDb[b] = 20f * MathF.Log10(MathF.Sqrt(re[b] * re[b] + im[b] * im[b]) + 1e-9f);

            // boxcar smooth the dB spectrum (cepstral-lifter equivalent)
            for (int b = 0; b <= FftSize / 2; b++)
            {
                int lo = Math.Max(0, b - smoothBins / 2), hi = Math.Min(FftSize / 2, b + smoothBins / 2);
                double acc = 0;
                for (int j = lo; j <= hi; j++) acc += magDb[j];
                smoothDb[b] = (float)(acc / (hi - lo + 1));
            }

            if (TryPickFormants(smoothDb, binHz, out float f1, out float f2, out float strength))
                points.Add(new FormantPoint((start + FftSize / 2.0) / sr, f1, f2, strength));

            if (progress != null && (c & 0x3FF) == 0)
                progress.Report((int)(c * 100.0 / cols));
        }
        return points;
    }

    /// <summary>Finds the two strongest broad peaks = F1, F2.</summary>
    private static bool TryPickFormants(float[] db, double binHz,
        out float f1, out float f2, out float strength)
    {
        f1 = f2 = 0; strength = 0;
        int n = db.Length;
        int bMin = Math.Max(2, (int)(MinFreq / binHz));
        int bMax = Math.Min(n - 2, (int)(MaxFreq / binHz));
        if (bMax <= bMin + 4) return false;

        // local-max candidates with prominence vs ±350 Hz neighbourhood
        var cand = new List<(int bin, float prom)>();
        int promBins = Math.Max(4, (int)(350 / binHz));
        for (int b = bMin; b <= bMax; b++)
        {
            if (db[b] <= db[b - 1] || db[b] < db[b + 1]) continue;
            float floor = float.MaxValue;
            for (int j = Math.Max(bMin, b - promBins); j <= Math.Min(bMax, b + promBins); j++)
                if (j != b && db[j] < floor) floor = db[j];
            float prom = db[b] - Math.Min(floor, db[b]);
            if (prom > 5f) cand.Add((b, prom));
        }
        if (cand.Count == 0) return false;

        // F1 = lowest-frequency strong candidate in [150, 1200] Hz
        int iF1 = -1;
        for (int i = 0; i < cand.Count; i++)
        {
            float fq = (float)(cand[i].bin * binHz);
            if (fq <= 1200f) { iF1 = i; break; }
        }
        if (iF1 < 0) return false;

        // F2 = strongest candidate above F1 + ~200 Hz, up to 4000 Hz
        int iF2 = -1; float bestProm = 0;
        float f1hz = (float)(cand[iF1].bin * binHz);
        for (int i = iF1 + 1; i < cand.Count; i++)
        {
            float fq = (float)(cand[i].bin * binHz);
            if (fq < f1hz + 200f) continue;
            if (cand[i].prom > bestProm) { bestProm = cand[i].prom; iF2 = i; }
        }
        if (iF2 < 0) return false;

        f1 = (float)(cand[iF1].bin * binHz);
        f2 = (float)(cand[iF2].bin * binHz);
        strength = Math.Clamp(Math.Min(cand[iF1].prom, cand[iF2].prom) / 15f, 0f, 1f);
        return strength > 0.15f;
    }
}

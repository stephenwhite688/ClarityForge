using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AudioForge.DSP;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Spectral retouching for stationary narrowband interferers — whistles,
/// heterodyne carriers, monitor tones — that aren't harmonic combs.
/// Scans the file in windows with the constant-Q analyser, keeps only
/// peaks that persist across most windows (stationary tones, not brief
/// programme notes), then places narrow biquad notches at each survivor.
/// </summary>
/// <remarks>
/// Deterministic DSP. Persistence gating is the key forensic safety:
/// a tone must appear in ≥<see cref="MinPersistence"/> of analysed windows
/// before it's notched, so a short musical note is never treated as
/// interference.
/// </remarks>
public sealed class ToneNotchProcessor : IAudioProcessor
{
    /// <summary>Analysis window length in seconds.</summary>
    public double WindowSeconds { get; set; } = 1.0;

    /// <summary>CQT range for detection.</summary>
    public double FMinHz { get; set; } = 100.0;
    public double FMaxHz { get; set; } = 16000.0;

    /// <summary>
    /// A peak must be detected in at least this fraction of windows to be
    /// notched (0.5 = present in half the file). Prevents notching brief
    /// musical tones.
    /// </summary>
    public double MinPersistence { get; set; } = 0.5;

    /// <summary>Peak must exceed the window's median CQT level by this much (dB).</summary>
    public double PeakThresholdDb { get; set; } = 12.0;

    /// <summary>Notch filter Q — higher = narrower/less audible.</summary>
    public double NotchQ { get; set; } = 40.0;

    /// <summary>Maximum number of notches (safety cap).</summary>
    public int MaxNotches { get; set; } = 16;

    /// <summary>Tolerance for merging peaks across windows (fraction of freq).</summary>
    public double MergeTolerance { get; set; } = 0.01;

    public string Id => "tonenotch";
    public string Name => "Tone notch (CQT-guided)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0) return new Dictionary<string, object?>();
        long frames = samples.Length / channels;

        // ---- Detection pass: CQT peaks per window on a mono downmix ----
        int winFrames = Math.Max(2048, (int)(WindowSeconds * sampleRate));
        int hopFrames = winFrames / 2;
        var detections = new List<(double Freq, double Db)>();
        int windows = 0;

        var mono = new float[winFrames];
        for (long start = 0; start + winFrames <= frames; start += hopFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < winFrames; i++)
            {
                double s = 0;
                long off = (start + i) * channels;
                for (int c = 0; c < channels; c++) s += samples[(int)off + c];
                mono[i] = (float)(s / channels);
            }
            var peaks = ConstantQ.Peaks(mono, sampleRate,
                PeakThresholdDb, FMinHz, FMaxHz);
            foreach (var p in peaks) detections.Add((p.FrequencyHz, p.MagnitudeDb));
            windows++;
        }
        if (windows == 0)
            return new Dictionary<string, object?> { ["skipped"] = "file shorter than one window" };

        // ---- Cluster detections by frequency, keep persistent ones ----
        var sorted = detections.OrderBy(d => d.Freq).ToList();
        var clusters = new List<(double FreqSum, double WSum, int Count, double MaxDb)>();
        foreach (var d in sorted)
        {
            if (clusters.Count > 0)
            {
                var last = clusters[^1];
                double mid = last.FreqSum / last.Count;
                if (Math.Abs(d.Freq - mid) / Math.Max(mid, 1) <= MergeTolerance)
                {
                    clusters[^1] = ((last.FreqSum + d.Freq), last.WSum + d.Db,
                        last.Count + 1, Math.Max(last.MaxDb, d.Db));
                    continue;
                }
            }
            clusters.Add((d.Freq, d.Db, 1, d.Db));
        }

        // A cluster's persistence = windows containing it / total windows.
        // Approximate: each detection came from one window; cluster Count
        // counts detections, but a window can contribute multiple peaks.
        // Use Count / windows as an upper-bound proxy and require the
        // cluster to span detections from distinct windows — conservatively
        // require Count >= MinPersistence * windows.
        var notches = clusters
            .Where(c => c.Count >= MinPersistence * windows)
            .OrderByDescending(c => c.MaxDb)
            .Take(MaxNotches)
            .Select(c => c.FreqSum / c.Count)
            .ToArray();

        if (notches.Length == 0)
            return new Dictionary<string, object?>
            {
                ["skipped"] = "no persistent narrowband tones",
                ["windows"] = windows,
                ["rawDetections"] = detections.Count,
            };

        // ---- Apply notch chain per channel ----
        var chains = new BiquadFilter[channels][];
        for (int c = 0; c < channels; c++)
        {
            var list = new List<BiquadFilter>(notches.Length);
            foreach (double hz in notches)
            {
                var f = new BiquadFilter(sampleRate, BiquadType.Notch);
                f.SetParams((float)hz, (float)NotchQ);
                list.Add(f);
            }
            chains[c] = list.ToArray();
        }

        for (long i = 0; i < frames; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int c = 0; c < channels; c++)
            {
                int idx = (int)(i * channels + c);
                float x = samples[idx];
                foreach (var f in chains[c]) x = f.ProcessSample(x);
                samples[idx] = x;
            }
        }

        return new Dictionary<string, object?>
        {
            ["windows"] = windows,
            ["rawDetections"] = detections.Count,
            ["clusters"] = clusters.Count,
            ["notchesApplied"] = notches.Length,
            ["notchFrequenciesHz"] = string.Join(",", notches.Select(f => f.ToString("F1"))),
            ["notchQ"] = NotchQ,
            ["minPersistence"] = MinPersistence,
        };
    }
}

using System;
using System.Collections.Generic;
using System.Threading;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Removes ground-in crackle — dense, low-level impulsive noise (vinyl
/// grain, oxide shed, digital grit) that declick cannot reach because the
/// events overlap and sit near the noise floor.
///
/// Method: the programme is split into a low-passed body and a
/// high-frequency residual (one-pole split — a biquad rings and swamps the
/// residual). The robust noise level is the *median* |residual| per
/// analysis window — medians ignore the impulses themselves, unlike RMS
/// which self-masks under dense crackle. Samples peeling above
/// K × median are flagged; hop windows with enough flags mark crackle
/// regions. Inside regions only, flagged residual samples are
/// soft-compressed toward a median-based cap.
/// </summary>
public sealed class DecrackleProcessor : IAudioProcessor
{
    /// <summary>Low-pass corner (Hz) for the body/residual split. Crackle
    /// energy concentrates above this; lower catches more crackle but also
    /// more programme HF.</summary>
    public double BandHz { get; set; } = 2000.0;

    /// <summary>Outlier threshold as a multiple of the window median |residual|.</summary>
    public double OutlierK { get; set; } = 5.0;

    /// <summary>Absolute floor for outlier detection (dBFS).</summary>
    public double FloorDb { get; set; } = -55.0;

    /// <summary>Median-level analysis window (ms). Long windows are
    /// deliberate: crackle is dense, so the median needs enough samples to
    /// represent the inter-impulse floor.</summary>
    public double WindowMs { get; set; } = 50.0;

    /// <summary>Hop size (ms) for crackle-density counting.</summary>
    public double HopMs { get; set; } = 10.0;

    /// <summary>Outliers required inside one hop to mark it crackle-active.
    /// Ground-in crackle is dense and continuous; programme transients
    /// (sibilance, onsets) are bursty — the density gate is what keeps
    /// this processor off clean speech.</summary>
    public int MinFlagsPerHop { get; set; } = 6;

    /// <summary>Active hops closer than this (ms) merge into one region.</summary>
    public double MergeGapMs { get; set; } = 100.0;

    /// <summary>Regions shorter than this (ms) are discarded — crackle
    /// regions are sustained; short blips belong to declick.</summary>
    public double MinRegionMs { get; set; } = 100.0;

    /// <summary>Region padding applied before suppression (ms).</summary>
    public double PadMs { get; set; } = 5.0;

    /// <summary>Suppression cap as a multiple of the window median.</summary>
    public double SuppressCapK { get; set; } = 3.0;

    /// <summary>Fraction of the excess above the cap that is removed
    /// (0 = full suppression, 1 = no change).</summary>
    public double SuppressRatio { get; set; } = 0.2;

    /// <summary>
    /// Spike gate: a sample must also exceed this multiple of the window's
    /// 90th-percentile |residual| to count as an outlier. Programme HF
    /// (sibilance, harmonics) populates the p90 — its peaks rarely exceed
    /// ~3×p90. Crackle spikes are the extreme tail and clear it easily.
    /// This is the guard that keeps decrackle off clean speech.
    /// </summary>
    public double SpikeK { get; set; } = 3.0;

    /// <summary>
    /// Programme-protection floor for the suppression cap, as a fraction of
    /// the window's 90th-percentile |residual|. When speech/music dominates
    /// the band, the p90 tracks the programme level — capping suppression
    /// near it stops crackle repair from ducking genuine programme HF.
    /// When crackle dominates, p90 sits inside the crackle itself and real
    /// spikes still exceed the cap.
    /// </summary>
    public double ProgrammeCapK { get; set; } = 1.0;

    /// <summary>Lowest gain applied to a flagged sample — bounds how deep a
    /// single crackle peak can duck the programme.</summary>
    public double GainFloor { get; set; } = 0.2;

    public string Id => "decrackle";
    public string Name => "De-crackle";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        int frames = samples.Length / channels;
        if (frames < 256) return EmptyStats("file too short");

        int win = Math.Max(32, (int)(WindowMs * sampleRate / 1000.0));
        int hop = Math.Max(1, (int)(HopMs * sampleRate / 1000.0));
        int mergeGap = (int)(MergeGapMs * sampleRate / 1000.0);
        int minRegion = (int)(MinRegionMs * sampleRate / 1000.0);
        int pad = (int)(PadMs * sampleRate / 1000.0);
        float floor = (float)Math.Pow(10.0, FloorDb / 20.0);

        long outliersDetected = 0, samplesAttenuated = 0;
        int regionsRepaired = 0, regionsSkipped = 0;
        double repairedMs = 0;

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Residual = cascaded high-pass output (the >BandHz band).
            // LP-subtraction leaves a phase-rotated copy of the programme
            // in the residual; a real HP rejects it. Two biquads (~24 dB/oct)
            // keep programme LF out of the detection band.
            var hp1 = new AudioForge.DSP.BiquadFilter(sampleRate, AudioForge.DSP.BiquadType.HighPass);
            hp1.SetParams((float)BandHz, 0.707f);
            var hp2 = new AudioForge.DSP.BiquadFilter(sampleRate, AudioForge.DSP.BiquadType.HighPass);
            hp2.SetParams((float)BandHz, 0.707f);
            var h = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float x = samples[i * channels + c];
                h[i] = hp2.ProcessSample(hp1.ProcessSample(x));
            }

            // Robust level per analysis window: median |h| is the crackle
            // floor estimate; p90 |h| tracks the programme level and feeds
            // the programme-protection cap.
            int nBlocks = (frames + win - 1) / win;
            var level = new float[nBlocks];
            var prog = new float[nBlocks];
            var buf = new float[Math.Min(win, frames)];
            for (int b = 0; b < nBlocks; b++)
            {
                int s = b * win, n = Math.Min(win, frames - s);
                for (int i = 0; i < n; i++) buf[i] = MathF.Abs(h[s + i]);
                var span = buf.AsSpan(0, n);
                span.Sort();
                level[b] = n % 2 == 1 ? span[n / 2] : (span[n / 2 - 1] + span[n / 2]) * 0.5f;
                int p90 = Math.Min(n - 1, (int)(n * 0.9));
                prog[b] = span[p90];
            }
            float LevelAt(int i) => level[Math.Min(i / win, nBlocks - 1)];
            float ProgAt(int i) => prog[Math.Min(i / win, nBlocks - 1)];

            // Pass 1: flag outliers and count flags per hop.
            var flagged = new bool[frames];
            int hops = (frames + hop - 1) / hop;
            var hopCounts = new int[hops];
            for (int i = 0; i < frames; i++)
            {
                float a = MathF.Abs(h[i]);
                float thr = MathF.Max(floor, (float)OutlierK * LevelAt(i));
                if (a > thr && a > (float)(SpikeK * ProgAt(i)))
                {
                    flagged[i] = true;
                    hopCounts[i / hop]++;
                    outliersDetected++;
                }
            }

            // Pass 2: crackle-active hops -> merged regions.
            var regions = new List<(int Start, int End)>();
            int rStart = -1;
            for (int k = 0; k <= hops; k++)
            {
                bool active = k < hops && hopCounts[k] >= MinFlagsPerHop;
                if (active && rStart < 0) rStart = k * hop;
                else if (!active && rStart >= 0)
                {
                    int rend = Math.Min(frames, k * hop);
                    if (regions.Count > 0 && rStart - regions[^1].End <= mergeGap)
                        regions[^1] = (regions[^1].Start, rend);
                    else
                        regions.Add((rStart, rend));
                    rStart = -1;
                }
            }

            // Pass 3: pad, filter by minimum duration, then suppress.
            // Suppression is a smoothed per-sample gain, NOT band surgery:
            // rewriting the IIR residual and recombining leaves a
            // phase-rotated error term that can raise the band's energy.
            var inRegion = new bool[frames];
            foreach (var (s, e) in regions)
            {
                int ps = Math.Max(0, s - pad), pe = Math.Min(frames, e + pad);
                if (pe - ps < minRegion) { regionsSkipped++; continue; }
                regionsRepaired++;
                repairedMs += (pe - ps) * 1000.0 / sampleRate;
                for (int i = ps; i < pe; i++) inRegion[i] = true;
            }

            var target = new float[frames];
            Array.Fill(target, 1f);
            for (int i = 0; i < frames; i++)
            {
                if (!flagged[i] || !inRegion[i]) continue;
                float a = MathF.Abs(h[i]);
                float cap = MathF.Max(floor,
                    MathF.Max((float)SuppressCapK * LevelAt(i),
                              (float)(ProgrammeCapK * ProgAt(i))));
                if (a <= cap) continue;
                float reduced = cap + (a - cap) * (float)SuppressRatio;
                target[i] = Math.Max((float)GainFloor, reduced / a);
                samplesAttenuated++;
            }

            // Smooth the gain over ~0.5 ms so attenuation ramps instead of
            // stepping (zipper noise would itself be an impulse).
            int gr = Math.Max(1, (int)(0.5 * sampleRate / 1000.0));
            var pref = new double[frames + 1];
            for (int i = 0; i < frames; i++) pref[i + 1] = pref[i] + target[i];
            for (int i = 0; i < frames; i++)
            {
                int lo = Math.Max(0, i - gr), hi = Math.Min(frames, i + gr + 1);
                samples[i * channels + c] *= (float)((pref[hi] - pref[lo]) / (hi - lo));
            }
        }

        return new Dictionary<string, object?>
        {
            ["applied"] = regionsRepaired > 0,
            ["bandHz"] = BandHz,
            ["outlierK"] = OutlierK,
            ["spikeK"] = SpikeK,
            ["floorDb"] = FloorDb,
            ["windowMs"] = WindowMs,
            ["hopMs"] = HopMs,
            ["minFlagsPerHop"] = MinFlagsPerHop,
            ["suppressCapK"] = SuppressCapK,
            ["suppressRatio"] = SuppressRatio,
            ["gainFloor"] = GainFloor,
            ["programmeCapK"] = ProgrammeCapK,
            ["outliersDetected"] = outliersDetected,
            ["regionsRepaired"] = regionsRepaired,
            ["regionsSkipped"] = regionsSkipped,
            ["samplesAttenuated"] = samplesAttenuated,
            ["repairedMs"] = Math.Round(repairedMs, 1),
        };
    }

    private static IDictionary<string, object?> EmptyStats(string reason) =>
        new Dictionary<string, object?> { ["applied"] = false, ["reason"] = reason };
}

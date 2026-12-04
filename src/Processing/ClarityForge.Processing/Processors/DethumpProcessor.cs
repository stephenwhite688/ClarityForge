using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.DSP;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Detects and removes low-frequency thumps, bumps and handling noise —
/// brief (< ~1 s) bursts of energy below ~120 Hz with a fast attack and
/// exponential decay (mic handling, table knocks, edit splice bursts).
///
/// Method: each channel is split into a low band (cascaded low-pass
/// biquads) and its complement. The low-band envelope is compared against
/// a robust median baseline with hysteresis (fast trigger, slow release);
/// runs are padded and the low band inside each run is gain-ducked toward
/// <see cref="DuckFloor"/> with 10 ms edge ramps. Programme content above
/// the band is untouched.
/// </summary>
public sealed class DethumpProcessor : IAudioProcessor
{
    /// <summary>Low-band corner (Hz). Thumps live below this.</summary>
    public double LfCutoffHz { get; set; } = 120.0;

    /// <summary>Envelope must exceed the median baseline by this ratio
    /// (linear amplitude, e.g. 5 = ~14 dB).</summary>
    public double ThresholdRatio { get; set; } = 5.0;

    /// <summary>Absolute envelope floor (dBFS) so quiet material still
    /// triggers on clearly-audible thumps.</summary>
    public double FloorDb { get; set; } = -50.0;

    /// <summary>Envelope smoothing time constant (ms).</summary>
    public double EnvelopeMs { get; set; } = 3.0;

    /// <summary>Detected runs shorter than this (ms) are ignored — those
    /// are clicks, declick's job.</summary>
    public double MinThumpMs { get; set; } = 10.0;

    /// <summary>Detected runs longer than this (ms) are ignored — sustained
    /// bass is programme, not a thump.</summary>
    public double MaxThumpMs { get; set; } = 800.0;

    /// <summary>Runs separated by less than this (ms) merge — thump decays
    /// often dip briefly below threshold mid-event.</summary>
    public double MergeGapMs { get; set; } = 100.0;

    /// <summary>Repair region padding around each thump (ms).</summary>
    public double PadMs { get; set; } = 15.0;

    /// <summary>Fraction of the low band left during a thump (0 = full
    /// suppression, 1 = no change). 0.1 ≈ −20 dB residual.</summary>
    public double DuckFloor { get; set; } = 0.1;

    public string Id => "dethump";
    public string Name => "De-thump";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        int frames = samples.Length / channels;
        if (frames < 256) return EmptyStats("file too short");

        int minThump = (int)(MinThumpMs * sampleRate / 1000.0);
        int maxThump = (int)(MaxThumpMs * sampleRate / 1000.0);
        int mergeGap = (int)(MergeGapMs * sampleRate / 1000.0);
        int pad = (int)(PadMs * sampleRate / 1000.0);
        float floor = (float)Math.Pow(10.0, FloorDb / 20.0);
        float envK = 1.0f - MathF.Exp(-1.0f / Math.Max(1f, (float)(EnvelopeMs * sampleRate / 1000.0)));

        long thumpsRepaired = 0, thumpsSkipped = 0, thumpSamples = 0;
        double repairedMs = 0;

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Low band via forward-backward (filtfilt) filtering: zero phase,
            // so lf is time-aligned with the programme's true LF content.
            // A causal LP lags ~100° at the thump band and subtracting it
            // AMPLIFIES the very tone we are removing.
            // The channel is odd-reflection padded first: without padding the
            // filter startup transient corrupts ~100 ms at each edge and
            // reads as a thump on clean material.
            BiquadFilter NewLp() { var f = new BiquadFilter(sampleRate, BiquadType.LowPass); f.SetParams((float)LfCutoffHz, 0.707f); return f; }
            var lpA1 = NewLp(); var lpA2 = NewLp();
            var lpB1 = NewLp(); var lpB2 = NewLp();

            var xc = new float[frames];
            for (int i = 0; i < frames; i++) xc[i] = samples[i * channels + c];

            int padLen = Math.Min(frames / 2, sampleRate / 2);
            int np = frames + 2 * padLen;
            var xp = new float[np];
            // Odd extension ABOUT THE ENDPOINT VALUE (x[-k] = 2x[0]-x[k]):
            // continues the waveform's slope through the junction. Plain
            // index mirroring (x[-k]=x[k]) leaves a derivative cusp that
            // filtfilt rings on for ~50 ms at each edge.
            float x0 = xc[0], x1 = xc[frames - 1];
            for (int i = -padLen; i < 0; i++) xp[i + padLen] = 2f * x0 - xc[-i];
            for (int i = 0; i < frames; i++) xp[i + padLen] = xc[i];
            for (int i = frames; i < frames + padLen; i++) xp[i + padLen] = 2f * x1 - xc[2 * frames - 2 - i];

            var y1 = new float[np];
            for (int i = 0; i < np; i++)
                y1[i] = lpA2.ProcessSample(lpA1.ProcessSample(xp[i]));
            var lfPad = new float[np];
            for (int j = 0; j < np; j++)
                lfPad[np - 1 - j] = lpB2.ProcessSample(lpB1.ProcessSample(y1[np - 1 - j]));
            var lf = new float[frames];
            Array.Copy(lfPad, padLen, lf, 0, frames);
            var env = new float[frames];
            float envState = 0f;
            for (int i = 0; i < frames; i++)
            {
                envState += (MathF.Abs(lf[i]) - envState) * envK;
                env[i] = envState;
            }

            // Robust baseline: median of a strided envelope sample.
            var stride = Math.Max(1, frames / 20000);
            var sampleEnv = new List<float>((frames + stride - 1) / stride);
            for (int i = 0; i < frames; i += stride) sampleEnv.Add(env[i]);
            sampleEnv.Sort();
            float median = sampleEnv[sampleEnv.Count / 2];
            float thr = MathF.Max(floor, median * (float)ThresholdRatio);

            // Hysteresis: trigger on the high threshold, hold the run open
            // until the envelope falls below the low threshold — thump
            // decays tail off gradually and a single threshold clips the
            // event to its attack.
            float thrLow = MathF.Max(floor * 0.5f, median * (float)(ThresholdRatio * 0.35));

            // Candidate runs: env > thrHigh opens, env < thrLow closes.
            var runs = new List<(int Start, int End)>();
            int rs = -1;
            for (int i = 0; i <= frames; i++)
            {
                float e = i < frames ? env[i] : 0f;
                if (rs < 0)
                {
                    if (e > thr) rs = i;
                }
                else if (e < thrLow)
                {
                    if (runs.Count > 0 && rs - runs[^1].End <= mergeGap)
                        runs[^1] = (runs[^1].Start, i);
                    else
                        runs.Add((rs, i));
                    rs = -1;
                }
            }

            // Keep plausible thumps and pad the repair regions.
            var repairs = new List<(int Start, int End)>();
            foreach (var (s, e) in runs)
            {
                int dur = e - s;
                if (dur < minThump || dur > maxThump) { thumpsSkipped++; continue; }
                repairs.Add((Math.Max(0, s - pad), Math.Min(frames, e + pad)));
                thumpsRepaired++;
                thumpSamples += dur;
                repairedMs += dur * 1000.0 / sampleRate;
            }

            if (repairs.Count == 0) continue;

            // Duck the low band inside each repair region: lfRep = lf × duck,
            // where duck ramps 1 → DuckFloor → 1 across the region. Scaling
            // the extracted LF (rather than substituting an interpolated
            // estimate) keeps the result phase-consistent — no foreign
            // signal is introduced and programme LF outside the event is
            // untouched.
            var lfRep = (float[])lf.Clone();
            int ramp = Math.Max(1, (int)(10.0 * sampleRate / 1000.0));
            foreach (var (ps, pe) in repairs)
            {
                for (int i = ps; i < pe; i++)
                {
                    // Edge distance normalised to [0,1] over the ramp:
                    // duck = 1 at the region boundary, DuckFloor inside.
                    float edge = MathF.Min(i - ps, pe - 1 - i) / (float)ramp;
                    float t = MathF.Min(edge, 1f);
                    float duck = 1f - (1f - (float)DuckFloor) * t;
                    lfRep[i] = lf[i] * duck;
                }
            }

            // Recombine: out = x - lf + lfRep  =>  x += (lfRep - lf).
            // The LF estimate lags the true LF (filter phase), so the delta
            // can push a sample outside [-1, 1] on hot material — clamp the
            // result rather than introduce clipping.
            for (int i = 0; i < frames; i++)
            {
                float d = lfRep[i] - lf[i];
                if (d == 0f) continue;
                int idx = i * channels + c;
                float y = samples[idx] + d;
                samples[idx] = y is > 1f ? 1f : y is < -1f ? -1f : y;
            }
        }

        return new Dictionary<string, object?>
        {
            ["applied"] = thumpsRepaired > 0,
            ["lfCutoffHz"] = LfCutoffHz,
            ["thresholdRatio"] = ThresholdRatio,
            ["floorDb"] = FloorDb,
            ["minThumpMs"] = MinThumpMs,
            ["maxThumpMs"] = MaxThumpMs,
            ["duckFloor"] = DuckFloor,
            ["thumpsDetected"] = thumpsRepaired + thumpsSkipped,
            ["thumpsRepaired"] = thumpsRepaired,
            ["thumpsSkipped"] = thumpsSkipped,
            ["thumpSamples"] = thumpSamples,
            ["repairedMs"] = Math.Round(repairedMs, 1),
        };
    }

    private static IDictionary<string, object?> EmptyStats(string reason) =>
        new Dictionary<string, object?> { ["applied"] = false, ["reason"] = reason };
}

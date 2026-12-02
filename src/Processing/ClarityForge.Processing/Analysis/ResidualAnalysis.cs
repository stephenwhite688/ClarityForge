using System;
using System.Collections.Generic;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Analysis;

/// <summary>
/// Residual ("what was removed") analysis — the forensic counterpart of
/// every restoration stage. Because the chain is deterministic and
/// phase-aligned, <c>residual = input − output</c> isolates exactly the
/// signal the processors stripped. If intelligible speech appears in the
/// residual, the chain over-processed; if the residual is pure stationary
/// noise, the removal was clean. This is the data behind the
/// residual-audition bus.
/// </summary>
public static class ResidualAnalysis
{
    /// <summary>Statistics describing the removed signal.</summary>
    public sealed class ResidualStats
    {
        /// <summary>RMS level of the residual in dBFS.</summary>
        public double ResidualRmsDbfs { get; init; }

        /// <summary>
        /// Energy removed relative to input: 10·log10(E_input / E_residual).
        /// Positive = processors stripped energy; &lt;0 means output gained
        /// energy (e.g. bandwidth extension synthesis).
        /// </summary>
        public double RemovedEnergyDb { get; init; }

        /// <summary>
        /// Fraction of residual energy concentrated in the speech band
        /// (300 Hz–3.4 kHz). High values with audible content suggest
        /// vocal material was stripped — an over-processing red flag.
        /// </summary>
        public double SpeechBandFraction { get; init; }

        /// <summary>Peak absolute residual amplitude.</summary>
        public double ResidualPeak { get; init; }
    }

    /// <summary>input − output, sample-aligned. Lengths must match.</summary>
    public static float[] ExtractResidual(float[] input, float[] output, int channels)
    {
        if (input.Length != output.Length)
            throw new ArgumentException("Input and output lengths differ.");
        var residual = new float[input.Length];
        for (int i = 0; i < input.Length; i++)
            residual[i] = input[i] - output[i];
        return residual;
    }

    /// <summary>Computes residual statistics between pre- and post-chain PCM.</summary>
    public static ResidualStats Analyze(
        float[] input, float[] output, int channels, int sampleRate,
        CancellationToken cancellationToken = default)
    {
        var residual = ExtractResidual(input, output, channels);

        double eIn = 0, eRes = 0;
        double peak = 0;
        for (int i = 0; i < residual.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double r = residual[i];
            double x = input[i];
            eIn += x * x;
            eRes += r * r;
            double a = Math.Abs(r);
            if (a > peak) peak = a;
        }
        int frames = residual.Length / Math.Max(1, channels);
        double rmsRes = frames > 0 ? Math.Sqrt(eRes / residual.Length) : 0;
        double removedDb = eRes > 1e-20 && eIn > 1e-20
            ? 10 * Math.Log10(eIn / eRes)
            : eRes <= 1e-20 ? double.PositiveInfinity : double.NegativeInfinity;

        // Speech-band fraction of residual energy via Welch-style FFT sum.
        double speechFrac = SpeechBandFractionOf(residual, channels, sampleRate, cancellationToken);

        return new ResidualStats
        {
            ResidualRmsDbfs = 20 * Math.Log10(Math.Max(rmsRes, 1e-12)),
            RemovedEnergyDb = removedDb,
            SpeechBandFraction = speechFrac,
            ResidualPeak = peak,
        };
    }

    /// <summary>
    /// Fraction of total residual spectral energy lying in 300 Hz–3.4 kHz.
    /// Uses a single big FFT over the middle of the file (up to 1M samples)
    /// — sufficient for a band-energy ratio on programme material.
    /// </summary>
    private static double SpeechBandFractionOf(
        float[] residual, int channels, int sampleRate, CancellationToken ct)
    {
        // Mono-mix a bounded analysis window.
        int frames = residual.Length / channels;
        int startFrame = frames / 4;
        int want = Math.Min(frames - startFrame, 1_000_000);
        if (want < 4096) return 0;

        // Mono downmix in chunks to bound memory.
        var mono = new float[want];
        for (int i = 0; i < want; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            double s = 0;
            int b = (startFrame + i) * channels;
            for (int c = 0; c < channels; c++) s += residual[b + c];
            mono[i] = (float)(s / channels);
        }

        // FFT size: next pow2 ≥ want, capped at 1<<20 for memory.
        int n = 1;
        while (n < want && n < (1 << 20)) n <<= 1;
        Array.Resize(ref mono, n);
        var w = WindowFunctions.GenerateProfile(WindowType.Hann, n);
        var re = new float[n];
        var im = new float[n];
        for (int i = 0; i < n; i++) re[i] = mono[i] * w[i];
        FFT.Compute(re, im);

        double binHz = (double)sampleRate / n;
        int lo = (int)Math.Ceiling(300.0 / binHz);
        int hi = (int)Math.Floor(3400.0 / binHz);
        hi = Math.Min(hi, n / 2);
        double eSpeech = 0, eTotal = 0;
        for (int b = 1; b <= n / 2; b++)
        {
            double p = (double)re[b] * re[b] + (double)im[b] * im[b];
            eTotal += p;
            if (b >= lo && b <= hi) eSpeech += p;
        }
        return eTotal > 1e-20 ? eSpeech / eTotal : 0;
    }

    /// <summary>
    /// Per-frame RMS of the residual signal in dBFS — the time series behind
    /// a confidence/hallucination overlay. Frames where residual energy is
    /// high relative to input indicate heavy removal (potential
    /// over-processing); near-zero residual means the output passed through
    /// untouched.
    /// </summary>
    /// <param name="residual">input − output interleaved PCM.</param>
    /// <param name="channels">Channel count.</param>
    /// <param name="sampleRate">Sample rate Hz.</param>
    /// <param name="frameMs">Frame length ms (default 20 ms ≈ STFT hop).</param>
    public static (double[] TimesSeconds, double[] RmsDbfs) FrameEnergySeries(
        float[] residual, int channels, int sampleRate, double frameMs = 20.0)
    {
        int frameSamples = Math.Max(1, (int)(sampleRate * frameMs / 1000.0));
        long frames = residual.Length / channels;
        int nFrames = (int)(frames / frameSamples);
        if (nFrames == 0) return (Array.Empty<double>(), Array.Empty<double>());

        var times = new double[nFrames];
        var db = new double[nFrames];
        for (int f = 0; f < nFrames; f++)
        {
            long start = (long)f * frameSamples * channels;
            int count = frameSamples * channels;
            double e = 0;
            for (int i = 0; i < count; i++) e += residual[(int)start + i] * residual[(int)start + i];
            double rms = Math.Sqrt(e / count);
            times[f] = f * frameSamples / (double)sampleRate;
            db[f] = 20 * Math.Log10(Math.Max(rms, 1e-12));
        }
        return (times, db);
    }
}

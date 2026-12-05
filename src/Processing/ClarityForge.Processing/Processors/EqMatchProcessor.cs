using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AudioForge.DSP.Analysis;
using AudioForge.IO.Codecs;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Spectral-match EQ: analyses the long-term average spectrum of a
/// reference recording and applies a smooth corrective EQ curve that moves
/// the exhibit's spectral shape toward it. The correction is realised as
/// a <b>linear-phase FIR</b> designed by frequency sampling — zero phase
/// distortion, so transients and inter-channel timing are preserved
/// (forensically important: no IIR phase smear).
///
/// Band gains come from the difference of the two shape-normalised
/// magnitude spectra (absolute level is left to loudness normalisation),
/// clamped to ±<see cref="MaxGainDb"/>, smoothed over
/// <see cref="SmoothOctaves"/>, tapered to unity outside
/// [<see cref="FminHz"/>, <see cref="FmaxHz"/>], and transformed to the
/// time domain via inverse FFT + windowing, then applied by
/// overlap-save convolution.
/// </summary>
public sealed class EqMatchProcessor : IAudioProcessor
{
    /// <summary>Path to the reference audio file whose spectral shape the
    /// exhibit is matched to. Required — the processor skips when unset.</summary>
    public string? ReferencePath { get; set; }

    /// <summary>Hard clamp on the correction curve (dB).</summary>
    public double MaxGainDb { get; set; } = 12.0;

    /// <summary>Lowest corrected frequency (Hz); the curve tapers to unity
    /// below ~1.5× this.</summary>
    public double FminHz { get; set; } = 30.0;

    /// <summary>Highest corrected frequency (Hz); null = Nyquist capped at
    /// 16 kHz. The curve tapers to unity above ~0.67× this.</summary>
    public double? FmaxHz { get; set; }

    /// <summary>Width of the smoothing window applied to the gain curve,
    /// in octaves (full width). The Welch spectra are already smooth, so
    /// the default is deliberately small — aggressive smoothing was found
    /// to halve correction accuracy on narrow features (see
    /// docs/validation-report.md methodology).</summary>
    public double SmoothOctaves { get; set; } = 0.05;

    /// <summary>Welch FFT size for the long-term spectra.</summary>
    public int WelchFftSize { get; set; } = 8192;

    public string Id => "eqmatch";
    public string Name => "EQ match";

    private sealed record RefData(float[] Samples, int SampleRate, int Channels);
    private static readonly ConcurrentDictionary<string, Lazy<RefData>> RefCache = new();

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ReferencePath) || !File.Exists(ReferencePath))
            return Stats(false, "no reference", null);

        RefData reference;
        try
        {
            reference = RefCache.GetOrAdd(Path.GetFullPath(ReferencePath),
                p => new Lazy<RefData>(() => Decode(p!), LazyThreadSafetyMode.ExecutionAndPublication))
                .Value;
        }
        catch (Exception ex)
        {
            return Stats(false, $"reference decode failed: {ex.Message}", null);
        }
        if (reference.Samples.Length == 0)
            return Stats(false, "reference is empty", null);

        // Long-term magnitude spectra → shape-normalised dB curves.
        var inSpec = AverageSpectrumDb(samples, channels, sampleRate, WelchFftSize, cancellationToken);
        var refSpec = AverageSpectrumDb(reference.Samples, reference.Channels,
            reference.SampleRate, WelchFftSize, cancellationToken);
        if (inSpec is null || refSpec is null)
            return Stats(false, "spectrum analysis failed", null);

        double nyq = Math.Min(sampleRate, reference.SampleRate) / 2.0;
        double fMax = Math.Min(FmaxHz ?? 16000.0, nyq * 0.95);
        if (fMax <= FminHz * 1.5)
            return Stats(false, "band range degenerate", null);

        // ---- design the FIR ----
        // Length: smallest pow2 giving ~6 Hz resolution, clamped.
        int firLen = 2048;
        while (firLen < 16384 && (double)sampleRate / firLen > 6.0)
            firLen <<= 1;
        int half = firLen / 2;
        double resHz = (double)sampleRate / firLen;

        // Desired gain (dB) at each non-negative frequency bin.
        var gainDb = new double[half + 1];
        for (int k = 0; k <= half; k++)
        {
            double f = k * resHz;
            double g = f <= 0 ? 0 : InterpDb(refSpec, f) - InterpDb(inSpec, f);
            g = Math.Clamp(g, -MaxGainDb, MaxGainDb);

            // Taper to unity outside the correction band (raised-cosine):
            // gain ramps 0→full over [Fmin/3, Fmin] and full→0 over
            // [fMax, 1.5×fMax].
            if (f < FminHz)
            {
                double t = (f - FminHz / 3.0) / (FminHz - FminHz / 3.0);
                g *= t <= 0 ? 0 : 0.5 * (1 - Math.Cos(Math.PI * Math.Min(t, 1.0)));
            }
            if (f > fMax)
            {
                double t = (f - fMax) / (fMax * 0.5);
                g *= t >= 1 ? 0 : 0.5 * (1 + Math.Cos(Math.PI * Math.Max(t, 0.0)));
            }
            gainDb[k] = g;
        }

        // Smooth the gain curve over ±SmoothOctaves/2 (log-frequency window).
        if (SmoothOctaves > 0.01)
        {
            var sm = new double[half + 1];
            const int smoothSamples = 16;
            for (int k = 1; k <= half; k++)
            {
                double f = k * resHz;
                double fLo = f / Math.Pow(2, SmoothOctaves / 2);
                double fHi = f * Math.Pow(2, SmoothOctaves / 2);
                double acc = 0; int cnt = 0;
                for (int j = 0; j <= smoothSamples; j++)
                {
                    double fj = fLo + (fHi - fLo) * j / smoothSamples;
                    int kj = (int)Math.Round(fj / resHz);
                    if (kj >= 0 && kj <= half) { acc += gainDb[kj]; cnt++; }
                }
                sm[k] = cnt > 0 ? acc / cnt : gainDb[k];
            }
            sm[0] = 0;
            gainDb = sm;
        }

        // ---- frequency sampling → impulse response ----
        // Build a real-even spectrum X[k] = 10^(g/20); forward FFT of a
        // real-even sequence equals N × its inverse transform, so
        // h[n] = Re(FFT(X))/N gives the zero-phase impulse response.
        var specRe = new float[firLen];
        var specIm = new float[firLen];
        for (int k = 0; k <= half; k++)
        {
            double a = Math.Pow(10.0, gainDb[k] / 20.0);
            specRe[k] = (float)a;
            if (k > 0) specRe[firLen - k] = (float)a;   // Hermitian mirror
        }
        FFT.Compute(specRe, specIm);
        var h = new float[firLen];
        for (int n = 0; n < firLen; n++) h[n] = specRe[n] / firLen;

        // Circularly shift zero-phase centre (index 0) to the middle,
        // then apply a Hann window for a clean finite impulse response.
        var taps = new float[firLen];
        for (int n = 0; n < firLen; n++)
        {
            int src = (n - half + firLen) % firLen;
            double w = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * n / (firLen - 1));
            taps[n] = (float)(h[src] * w);
        }
        // Normalise so the DC gain equals the designed value at 0 Hz
        // (should already be ~unity after the low-frequency taper).
        double sum = 0;
        for (int n = 0; n < firLen; n++) sum += taps[n];
        if (Math.Abs(sum) > 1e-6)
        {
            double wantDc = Math.Pow(10.0, gainDb[0] / 20.0);
            for (int n = 0; n < firLen; n++) taps[n] *= (float)(wantDc / sum);
        }

        // ---- overlap-save convolution per channel ----
        int block = 16384;
        while (block < firLen * 2) block <<= 1;
        int hop = block - firLen + 1;

        // Filter spectrum at block size (zero-phase taps, causal centre).
        var hRe = new float[block];
        var hIm = new float[block];
        Array.Copy(taps, hRe, firLen);
        FFT.Compute(hRe, hIm);

        int frames = samples.Length / channels;
        // The causal FIR delays output by `half` samples; compute extra tail
        // so the written signal is latency-compensated (zero-phase in
        // effect — important for forensic sync).
        int framesExt = frames + half;
        var chan = new float[frames];
        var outBuf = new float[framesExt];
        var xRe = new float[block];
        var xIm = new float[block];
        var yRe = new float[block];
        var yIm = new float[block];
        int blocks = (int)Math.Ceiling((double)framesExt / hop) + 1;

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < frames; i++) chan[i] = samples[i * channels + c];
            Array.Clear(outBuf);

            for (int b = 0; b < blocks; b++)
            {
                int feedStart = b * hop - (firLen - 1);   // pre-history = zeros
                Array.Clear(xRe); Array.Clear(xIm);
                for (int i = 0; i < block; i++)
                {
                    int idx = feedStart + i;
                    if (idx >= 0 && idx < frames) xRe[i] = chan[idx];
                }
                FFT.Compute(xRe, xIm);
                for (int i = 0; i < block; i++)
                {
                    yRe[i] = xRe[i] * hRe[i] - xIm[i] * hIm[i];
                    yIm[i] = xRe[i] * hIm[i] + xIm[i] * hRe[i];
                }
                // inverse FFT via conjugate trick: IFFT(Z) = conj(FFT(conj(Z)))/N
                for (int i = 0; i < block; i++) yIm[i] = -yIm[i];
                FFT.Compute(yRe, yIm);
                // valid overlap-save outputs: indices firLen-1 .. block-1
                int outStart = b * hop;
                for (int m = firLen - 1; m < block; m++)
                {
                    int oi = outStart + (m - (firLen - 1));
                    if (oi >= 0 && oi < framesExt) outBuf[oi] = yRe[m] / block;
                }
            }
            for (int i = 0; i < frames; i++) samples[i * channels + c] = outBuf[i + half];
        }

        return Stats(true, "matched", new Dictionary<string, object?>
        {
            ["taps"] = firLen,
            ["freqResolutionHz"] = Math.Round(resHz, 2),
            ["fminHz"] = FminHz,
            ["fmaxHz"] = Math.Round(fMax, 1),
            ["smoothOctaves"] = SmoothOctaves,
            ["maxGainDb"] = MaxGainDb,
        });
    }

    private static IDictionary<string, object?> Stats(bool applied, string detail,
        IDictionary<string, object?>? extra)
    {
        var d = new Dictionary<string, object?>
        {
            ["applied"] = applied,
            ["detail"] = detail,
        };
        if (extra is not null)
            foreach (var kv in extra) d[kv.Key] = kv.Value;
        return d;
    }

    // ---------- spectrum analysis ----------

    private sealed record Spectrum(double[] Db, double BinHz);

    /// <summary>Welch-averaged mono magnitude spectrum in dB, shape-normalised
    /// to zero mean over the analysis band (so only spectral *shape* drives
    /// the match, not absolute level).</summary>
    private static Spectrum? AverageSpectrumDb(float[] interleaved, int channels,
        int sampleRate, int fftSize, CancellationToken ct)
    {
        int frames = interleaved.Length / channels;
        if (frames < fftSize * 2) return null;
        int hop = fftSize / 2;
        var window = new float[fftSize];
        for (int i = 0; i < fftSize; i++)
            window[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / (fftSize - 1));

        int bins = fftSize / 2 + 1;
        var power = new double[bins];
        int count = 0;
        var re = new float[fftSize];
        var im = new float[fftSize];

        for (int start = 0; start + fftSize <= frames; start += hop)
        {
            if ((count & 31) == 0) ct.ThrowIfCancellationRequested();
            Array.Clear(re); Array.Clear(im);
            for (int i = 0; i < fftSize; i++)
            {
                double acc = 0;
                long f = start + i;
                for (int c = 0; c < channels; c++) acc += interleaved[f * channels + c];
                re[i] = (float)(acc / channels) * window[i];
            }
            FFT.Compute(re, im);
            for (int b = 0; b < bins; b++)
                power[b] += (double)re[b] * re[b] + (double)im[b] * im[b];
            count++;
        }
        if (count == 0) return null;

        double binHz = (double)sampleRate / fftSize;
        var db = new double[bins];
        double fLo = Math.Max(40.0, binHz * 2), fHi = sampleRate / 2.0 * 0.95;
        double sum = 0; int n = 0;
        for (int b = 0; b < bins; b++)
        {
            double f = b * binHz;
            double p = power[b] / count + 1e-20;
            db[b] = 10 * Math.Log10(p);
            if (f >= fLo && f <= fHi) { sum += db[b]; n++; }
        }
        // Shape-normalise: remove mean level so only the curve matters.
        double mean = n > 0 ? sum / n : 0;
        for (int b = 0; b < bins; b++) db[b] -= mean;
        return new Spectrum(db, binHz);
    }

    private static double InterpDb(Spectrum spec, double freqHz)
    {
        double pos = freqHz / spec.BinHz;
        int i0 = (int)Math.Floor(pos);
        if (i0 < 0) return spec.Db[0];
        if (i0 >= spec.Db.Length - 1) return spec.Db[^1];
        double t = pos - i0;
        return spec.Db[i0] * (1 - t) + spec.Db[i0 + 1] * t;
    }

    // ---------- reference decode ----------

    private static RefData Decode(string path)
    {
        var stream = CodecManager.ReadAsync(path).GetAwaiter().GetResult();
        using (stream)
        {
            int sr = stream.SampleRate, ch = stream.Channels;
            var buf = new float[(int)(stream.TotalFrames * ch)];
            int filled = 0;
            var scratch = new float[1 << 18];
            while (filled < buf.Length)
            {
                int frames = stream.ReadFramesInto(scratch,
                    Math.Min(scratch.Length / ch, (buf.Length - filled) / ch));
                if (frames <= 0) break;
                Array.Copy(scratch, 0, buf, filled, frames * ch);
                filled += frames * ch;
            }
            if (filled < buf.Length) Array.Resize(ref buf, filled);
            return new RefData(buf, sr, ch);
        }
    }
}

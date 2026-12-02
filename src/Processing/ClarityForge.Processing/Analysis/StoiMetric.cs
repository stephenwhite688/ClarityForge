using System;
using System.Collections.Generic;
using AudioForge.DSP;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Analysis;

/// <summary>
/// Short-Time Objective Intelligibility (STOI), Taal et al. 2010/2011 —
/// a faithful C# port of the reference pystoi algorithm. Compares a
/// processed ("degraded") signal against a reference ("clean") signal and
/// returns 0..1 intelligibility. Higher = closer to the reference.
///
/// Forensic use: STOI(input → output) measures how much intelligibility the
/// restoration chain preserved or recovered; STOI(cleanReference → output)
/// validates enhancement against ground truth in testing.
/// </summary>
public static class StoiMetric
{
    private const int TargetRate = 10_000;
    private const int NFrame = 256;      // analysis frame, samples @10kHz
    private const int Nfft = 512;
    private const int NumBands = 15;
    private const double MinFreq = 150.0;
    private const int SegmentFrames = 30;
    private const double BetaDb = -15.0;
    private const double DynRangeDb = 40.0;
    private const double Eps = 1e-10;

    /// <summary>
    /// Computes STOI between <paramref name="reference"/> (clean) and
    /// <paramref name="degraded"/>. Both are interleaved PCM at
    /// <paramref name="sampleRate"/>/<paramref name="channels"/>; they are
    /// averaged to mono internally. Lengths are equalised to the shorter.
    /// </summary>
    public static double Compute(
        float[] reference, float[] degraded,
        int sampleRate, int channels,
        CancellationToken cancellationToken = default)
    {
        if (reference.Length == 0 || degraded.Length == 0 || channels <= 0)
            return 0.0;

        int frames = Math.Min(reference.Length, degraded.Length) / channels;
        frames -= frames % channels;
        if (frames <= NFrame * 4)
            return 0.0;

        var xMono = ToMono(reference, channels, frames);
        var yMono = ToMono(degraded, channels, frames);

        xMono = ResampleTo10k(xMono, sampleRate, cancellationToken);
        yMono = ResampleTo10k(yMono, sampleRate, cancellationToken);

        int n = Math.Min(xMono.Length, yMono.Length);
        if (n < NFrame * SegmentFrames * 2)
            return 0.0;
        Array.Resize(ref xMono, n);
        Array.Resize(ref yMono, n);

        // Remove silent frames (mask driven by the reference, per spec).
        (xMono, yMono) = RemoveSilentFrames(xMono, yMono, cancellationToken);
        if (xMono.Length < NFrame * SegmentFrames)
            return 0.0;

        var xSpec = StftMagnitudes(xMono, cancellationToken); // bands × frames
        var ySpec = StftMagnitudes(yMono, cancellationToken);
        int t = Math.Min(xSpec.GetLength(1), ySpec.GetLength(1));
        if (t < SegmentFrames)
            return 0.0;

        // One-third-octave filterbank on NFFT/2+1 bins.
        var bands = BuildThirdOctaveBands(); // (band, bin) → 0/1

        // Apply OB matrix: x_tob[b, m] = sqrt(Σ_bins OBM[b,bin]·|X|²)
        var xTob = ApplyFilterbank(xSpec, bands, t);
        var yTob = ApplyFilterbank(ySpec, bands, t);

        // Segments of SegmentFrames consecutive frames.
        int numSeg = t - SegmentFrames + 1;
        double sumCorr = 0;
        var xs = new double[NumBands, SegmentFrames];
        var ys = new double[NumBands, SegmentFrames];

        for (int s = 0; s < numSeg; s++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Load this segment's 15×30 frame window.
            for (int b = 0; b < NumBands; b++)
                for (int f = 0; f < SegmentFrames; f++)
                {
                    xs[b, f] = xTob[b, s + f];
                    ys[b, f] = yTob[b, s + f];
                }
            double clip = Math.Pow(10.0, BetaDb / 20.0);

            for (int b = 0; b < NumBands; b++)
            {
                // Per-(segment,band) normalisation: scale y so its norm over
                // the 30 frames matches x's (pystoi axis=2 norm).
                double xn = 0, yn = 0;
                for (int f = 0; f < SegmentFrames; f++)
                {
                    xn += xs[b, f] * xs[b, f];
                    yn += ys[b, f] * ys[b, f];
                }
                double scale = Math.Sqrt(xn) / (Math.Sqrt(yn) + Eps);
                // Clip y' = min(y·scale, x·(1+clip)), then mean-subtract and
                // unit-normalise both vectors over the 30 frames.
                double xMean = 0, yMean = 0;
                for (int f = 0; f < SegmentFrames; f++)
                {
                    double yv = Math.Min(ys[b, f] * scale, xs[b, f] * (1 + clip));
                    ys[b, f] = yv;
                    xMean += xs[b, f];
                    yMean += yv;
                }
                xMean /= SegmentFrames;
                yMean /= SegmentFrames;

                double xn2 = 0, yn2 = 0, dot = 0;
                for (int f = 0; f < SegmentFrames; f++)
                {
                    double xv = xs[b, f] - xMean;
                    double yv = ys[b, f] - yMean;
                    xs[b, f] = xv;
                    ys[b, f] = yv;
                    xn2 += xv * xv;
                    yn2 += yv * yv;
                    dot += xv * yv;
                }
                double denom = Math.Sqrt(xn2) * Math.Sqrt(yn2);
                if (denom > Eps)
                    sumCorr += dot / denom;
            }
        }

        // pystoi divides by J*M (segments × bands) unconditionally.
        return numSeg > 0 ? sumCorr / (numSeg * NumBands) : 0.0;
    }

    /// <summary>Convenience overload for equal-length mono signals already at 10 kHz.</summary>
    public static double Compute10k(float[] reference, float[] degraded,
        CancellationToken cancellationToken = default)
        => Compute(reference, degraded, TargetRate, 1, cancellationToken);

    // ---------- internals ----------

    private static float[] ToMono(float[] interleaved, int channels, int sampleCount)
    {
        int frames = sampleCount / channels;
        var mono = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            double sum = 0;
            int b = i * channels;
            for (int c = 0; c < channels; c++) sum += interleaved[b + c];
            mono[i] = (float)(sum / channels);
        }
        return mono;
    }

    private static float[] ResampleTo10k(float[] mono, int sampleRate,
        CancellationToken cancellationToken)
    {
        if (sampleRate == TargetRate) return mono;
        var rs = new Resampler(sampleRate, TargetRate, 1);
        var outList = new List<float>(mono.Length * TargetRate / sampleRate + 4096);
        var outBuf = new float[8192];
        const int inChunk = 16384;
        var inBuf = new float[inChunk];
        for (int off = 0; off < mono.Length; off += inChunk)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n = Math.Min(inChunk, mono.Length - off);
            Array.Copy(mono, off, inBuf, 0, n);
            int produced = rs.ProcessBlock(inBuf, n, outBuf, outBuf.Length);
            for (int i = 0; i < produced; i++) outList.Add(outBuf[i]);
        }
        // Flush tail.
        for (int guard = 0; guard < 64; guard++)
        {
            int produced = rs.Flush(outBuf, outBuf.Length);
            for (int i = 0; i < produced; i++) outList.Add(outBuf[i]);
            if (produced == 0) break;
        }
        return outList.ToArray();
    }

    /// <summary>
    /// Drops frames whose windowed energy is &gt; DynRangeDb below the
    /// reference's loudest frame, then overlap-adds the survivors back to a
    /// time signal (pystoi remove_silent_frames).
    /// </summary>
    private static (float[] x, float[] y) RemoveSilentFrames(
        float[] x, float[] y, CancellationToken cancellationToken)
    {
        int hop = NFrame / 2;
        int numFrames = (x.Length - NFrame) / hop + 1;
        if (numFrames <= 0) return (x, y);

        var w = WindowFunctions.GenerateProfile(WindowType.Hann, NFrame);
        var energies = new double[numFrames];
        double maxE = double.MinValue;
        for (int m = 0; m < numFrames; m++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double e = 0;
            int start = m * hop;
            for (int i = 0; i < NFrame; i++)
            {
                double v = x[start + i] * w[i];
                e += v * v;
            }
            energies[m] = 10 * Math.Log10(e + Eps);
            if (energies[m] > maxE) maxE = energies[m];
        }

        var xFrames = new List<float[]>();
        var yFrames = new List<float[]>();
        for (int m = 0; m < numFrames; m++)
        {
            if (maxE - DynRangeDb - energies[m] >= 0) continue; // silent
            var xf = new float[NFrame];
            var yf = new float[NFrame];
            int start = m * hop;
            for (int i = 0; i < NFrame; i++)
            {
                xf[i] = x[start + i] * w[i];
                yf[i] = y[start + i] * w[i];
            }
            xFrames.Add(xf);
            yFrames.Add(yf);
        }
        if (xFrames.Count == 0) return (x, y);

        // OLA reconstruction (Hann hop=N/2 satisfies COLA).
        int outLen = (xFrames.Count - 1) * hop + NFrame;
        var xr = new float[outLen];
        var yr = new float[outLen];
        for (int m = 0; m < xFrames.Count; m++)
        {
            int start = m * hop;
            var xf = xFrames[m];
            var yf = yFrames[m];
            for (int i = 0; i < NFrame; i++)
            {
                xr[start + i] += xf[i];
                yr[start + i] += yf[i];
            }
        }
        return (xr, yr);
    }

    /// <summary>Returns |STFT|² per frame: (Nfft/2+1) bins × frames.</summary>
    private static double[,] StftMagnitudes(float[] signal, CancellationToken cancellationToken)
    {
        var w = WindowFunctions.GenerateProfile(WindowType.Hann, NFrame);
        int hop = NFrame / 2;
        int numFrames = (signal.Length - NFrame) / hop + 1;
        int bins = Nfft / 2 + 1;
        var power = new double[bins, numFrames];
        var re = new float[Nfft];
        var im = new float[Nfft];
        for (int m = 0; m < numFrames; m++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Array.Clear(re);
            Array.Clear(im);
            int start = m * hop;
            for (int i = 0; i < NFrame; i++)
                re[i] = signal[start + i] * w[i];
            FFT.Compute(re, im);
            for (int b = 0; b < bins; b++)
                power[b, m] = (double)re[b] * re[b] + (double)im[b] * im[b];
        }
        return power;
    }

    /// <summary>
    /// Builds the 15-band third-octave filterbank as a band→bin membership
    /// matrix (pystoi thirdoct, bin edges snapped to NFFT grid).
    /// </summary>
    private static bool[,] BuildThirdOctaveBands()
    {
        int bins = Nfft / 2 + 1;
        double binHz = (double)TargetRate / Nfft;
        var obm = new bool[NumBands, bins];
        for (int k = 0; k < NumBands; k++)
        {
            double fLow = MinFreq * Math.Pow(2.0, (2 * k - 1) / 6.0);
            double fHigh = MinFreq * Math.Pow(2.0, (2 * k + 1) / 6.0);
            int lo = (int)Math.Round(fLow / binHz);
            int hi = (int)Math.Round(fHigh / binHz);
            lo = Math.Max(0, Math.Min(bins - 1, lo));
            hi = Math.Max(lo + 1, Math.Min(bins, hi));
            for (int b = lo; b < hi; b++) obm[k, b] = true;
        }
        return obm;
    }

    /// <summary>x_tob[b,m] = sqrt(Σ_{bin∈band b} power[bin,m]).</summary>
    private static double[,] ApplyFilterbank(double[,] power, bool[,] obm, int frames)
    {
        var tob = new double[NumBands, frames];
        for (int b = 0; b < NumBands; b++)
        {
            for (int m = 0; m < frames; m++)
            {
                double sum = 0;
                for (int bin = 0; bin < power.GetLength(0); bin++)
                    if (obm[b, bin]) sum += power[bin, m];
                tob[b, m] = Math.Sqrt(sum);
            }
        }
        return tob;
    }
}

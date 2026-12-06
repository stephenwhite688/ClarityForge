using System;
using System.Threading;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing;

/// <summary>
/// Captured spectral patch for copy/patch spectral editing: complex STFT
/// frames covering a selection, restricted later to a frequency band at
/// paste time. Frames are stored per channel as [frame * fftSize + bin].
/// </summary>
public sealed class SpectralPatch
{
    public int FftSize, Hop, Channels, Frames;
    public double SampleRate, BinHz;
    public int BinLo, BinHi;
    public double StartSec, EndSec;
    public float[] Re = Array.Empty<float>();   // ((c*Frames)+f)*Fft + bin
    public float[] Im = Array.Empty<float>();
    public int Stride => FftSize;
    public int Index(int c, int f, int bin) => (c * Frames + f) * FftSize + bin;
}

/// <summary>
/// Frame-level spectral region editor: forward STFT over a selection
/// plus context → modify stored spectra → inverse STFT → overlap-add.
/// Mirrors <see cref="Stft.ProcessChannel"/>'s reflect-pad + COLA-normalised
/// OLA, but keeps every frame's spectrum addressable so ops can compare
/// or transplant frames (interpolation, copy/patch). Region length is
/// capped — this is an interactive edit, not a batch renderer.
/// </summary>
public static class SpectralRegionTool
{
    public const int FftSize = 2048;
    private const double MaxRegionSeconds = 60.0;

    public sealed class FrameBank
    {
        public int Count;
        public int Fft;
        public float[] Re = Array.Empty<float>();
        public float[] Im = Array.Empty<float>();
        public double[] CentreSec = Array.Empty<double>();
    }

    /// <summary>
    /// Runs <paramref name="edit"/> on the frame spectra covering
    /// [selStart, selEnd] × [freqLo, freqHi] Hz, then resynthesises.
    /// <paramref name="edit"/> receives (bank, firstInside, lastInside,
    /// bandLoBin, bandHiBin, binHz, channel) and may rewrite Re/Im in
    /// place. Outside-band bins and outside-frame spectra must be left
    /// untouched by the callback.
    /// </summary>
    public static void EditRegion(float[] samples, int channels, int sampleRate,
        double selStart, double selEnd, double freqLo, double freqHi,
        Action<FrameBank, int, int, int, int, double, int> edit,
        CancellationToken ct = default)
    {
        if (selEnd <= selStart) return;
        if (selEnd - selStart > MaxRegionSeconds)
            throw new InvalidOperationException($"Selection too long for spectral edit (>{MaxRegionSeconds}s)");
        int sr = sampleRate, ch = channels, fft = FftSize, hop = fft / 4;
        double binHz = (double)sr / fft;
        int kLo = Math.Clamp((int)Math.Ceiling(freqLo / binHz), 0, fft / 2);
        int kHi = Math.Clamp((int)Math.Floor(freqHi / binHz), kLo, fft / 2);

        double ctx = Math.Max(0.12, 2.0 * fft / sr);
        double ws = Math.Max(0, selStart - ctx);
        double we = Math.Min(samples.Length / (double)ch / sr, selEnd + ctx);
        int wStart = (int)(ws * sr), wEnd = Math.Min((int)(we * sr), samples.Length / ch);
        int workLen = wEnd - wStart;
        if (workLen < fft) return;

        var win = WindowFunctions.GenerateProfile(WindowType.Hann, fft);
        var win2 = new float[fft];
        for (int i = 0; i < fft; i++) win2[i] = win[i] * win[i];

        for (int c = 0; c < ch; c++)
        {
            ct.ThrowIfCancellationRequested();
            // extract channel span + reflect pad (same scheme as Stft.ProcessChannel)
            var padded = new float[workLen + 2 * fft];
            for (int i = 0; i < fft; i++)
            {
                int s0 = Math.Max(0, Math.Min(workLen - 1, i - fft));
                int s1 = Math.Max(0, Math.Min(workLen - 1, workLen - 1 - i));
                padded[fft - 1 - i] = samples[(wStart + s0) * ch + c];
                padded[fft + workLen + i] = samples[(wStart + s1) * ch + c];
            }
            for (int i = 0; i < workLen; i++)
                padded[fft + i] = samples[(wStart + i) * ch + c];

            int padLen = padded.Length;
            int maxFrames = padLen / hop + 2;
            var bank = new FrameBank
            {
                Count = 0, Fft = fft,
                Re = new float[maxFrames * fft],
                Im = new float[maxFrames * fft],
                CentreSec = new double[maxFrames],
            };
            var re = new float[fft];
            var im = new float[fft];
            for (int offset = 0; offset < padLen; offset += hop)
            {
                int avail = Math.Min(fft, padLen - offset);
                Array.Clear(re); Array.Clear(im);
                for (int i = 0; i < avail; i++) { re[i] = padded[offset + i] * win[i]; }
                FFT.Compute(re, im);
                int f = bank.Count++;
                Array.Copy(re, 0, bank.Re, f * fft, fft);
                Array.Copy(im, 0, bank.Im, f * fft, fft);
                // centre time in absolute seconds
                bank.CentreSec[f] = ws + (offset + fft * 0.5 - fft) / (double)sr;
            }

            // inside-frame range: frames whose centre lies in the selection
            int i0 = 0, i1 = -1;
            for (int f = 0; f < bank.Count; f++)
            {
                if (bank.CentreSec[f] >= selStart && bank.CentreSec[f] <= selEnd)
                { if (i1 < 0) i0 = f; i1 = f; }
            }
            if (i1 >= i0 && i1 > i0)
                edit(bank, i0, i1, kLo, kHi, binHz, c);

            // inverse + OLA back over the padded span
            var ola = new float[padLen + fft];
            var norm = new float[padLen + fft];
            for (int f = 0; f < bank.Count; f++)
            {
                int offset = f * hop;
                Array.Copy(bank.Re, f * fft, re, 0, fft);
                Array.Copy(bank.Im, f * fft, im, 0, fft);
                Stft.Inverse(re, im);
                for (int i = 0; i < fft; i++)
                {
                    int pos = offset + i;
                    if (pos >= ola.Length) break;
                    ola[pos] += re[i] * win[i];
                    norm[pos] += win2[i];
                }
            }
            for (int i = 0; i < workLen; i++)
            {
                int pos = fft + i;
                float v = norm[pos] > 1e-8f ? ola[pos] / norm[pos] : ola[pos];
                samples[(wStart + i) * ch + c] = v;
            }
        }
    }

    /// <summary>Spectral interpolation: frames inside the selection get a
    /// magnitude interpolated (log domain) between the nearest clean frames
    /// on each side, phased from the temporally nearer edge frame.</summary>
    public static void Interpolate(float[] samples, int channels, int sampleRate,
        double selStart, double selEnd, double freqLo, double freqHi,
        CancellationToken ct = default)
    {
        EditRegion(samples, channels, sampleRate, selStart, selEnd, freqLo, freqHi,
            (bank, i0, i1, kLo, kHi, binHz, ch) =>
            {
                int fft = bank.Fft;
                int a = Math.Max(0, i0 - 1);   // edge frame before
                int b = Math.Min(bank.Count - 1, i1 + 1); // edge frame after
                int span = Math.Max(1, i1 - i0);
                for (int f = i0; f <= i1; f++)
                {
                    double alpha = (f - i0) / (double)span;
                    int edge = alpha < 0.5 ? a : b;
                    int fo = f * fft, fe = edge * fft;
                    for (int k = kLo; k <= kHi; k++)
                    {
                        foreach (int kk in new[] { k, fft - k })
                        {
                            if (kk <= 0 || kk >= fft) continue;
                            double mA = Math.Sqrt(bank.Re[fe + kk] * bank.Re[fe + kk] + bank.Im[fe + kk] * bank.Im[fe + kk]);
                            // magnitude from the *other* edge for the far half? keep simple:
                            // use the selected edge frame's magnitude scaled toward the
                            // opposite edge by alpha — log-linear magnitude morph.
                            int other = edge == a ? b : a;
                            int fo2 = other * fft;
                            double mO = Math.Sqrt(bank.Re[fo2 + kk] * bank.Re[fo2 + kk] + bank.Im[fo2 + kk] * bank.Im[fo2 + kk]);
                            double mEdge = Math.Max(mA, 1e-9);
                            double mTarget = Math.Exp(Math.Log(mA + 1e-9) * (1 - alpha) + Math.Log(mO + 1e-9) * alpha);
                            // preserve the edge frame's phase, retune magnitude
                            double scale = mTarget / mEdge;
                            bank.Re[fo + kk] = (float)(bank.Re[fe + kk] * scale);
                            bank.Im[fo + kk] = (float)(bank.Im[fe + kk] * scale);
                        }
                    }
                }
            }, ct);
    }

    /// <summary>Capturs the complex spectra of a selection for later patching.</summary>
    public static SpectralPatch CapturePatch(float[] samples, int channels, int sampleRate,
        double selStart, double selEnd, double freqLo, double freqHi,
        CancellationToken ct = default)
    {
        int sr = sampleRate, ch = channels, fft = FftSize, hop = fft / 4;
        double binHz = (double)sr / fft;
        int kLo = Math.Clamp((int)Math.Ceiling(freqLo / binHz), 0, fft / 2);
        int kHi = Math.Clamp((int)Math.Floor(freqHi / binHz), kLo, fft / 2);
        double ctx = Math.Max(0.12, 2.0 * fft / sr);
        double ws = Math.Max(0, selStart - ctx);
        double we = Math.Min(samples.Length / (double)ch / sr, selEnd + ctx);
        int wStart = (int)(ws * sr), wEnd = Math.Min((int)(we * sr), samples.Length / ch);
        int workLen = wEnd - wStart;
        if (workLen < fft) throw new InvalidOperationException("Selection too short to capture");

        var win = WindowFunctions.GenerateProfile(WindowType.Hann, fft);
        int padLen = workLen + 2 * fft;
        int frameCount = (padLen - 1) / hop + 1;   // offsets 0,hop,...<padLen
        var patch = new SpectralPatch
        {
            FftSize = fft, Hop = hop, Channels = ch, Frames = frameCount,
            SampleRate = sr, BinHz = binHz, BinLo = kLo, BinHi = kHi,
            StartSec = selStart, EndSec = selEnd,
            Re = new float[ch * frameCount * fft],
            Im = new float[ch * frameCount * fft],
        };
        var re = new float[fft]; var im = new float[fft];

        for (int c = 0; c < ch; c++)
        {
            var padded = new float[padLen];
            for (int i = 0; i < fft; i++)
            {
                int s0 = Math.Max(0, Math.Min(workLen - 1, i - fft));
                int s1 = Math.Max(0, Math.Min(workLen - 1, workLen - 1 - i));
                padded[fft - 1 - i] = samples[(wStart + s0) * ch + c];
                padded[fft + workLen + i] = samples[(wStart + s1) * ch + c];
            }
            for (int i = 0; i < workLen; i++)
                padded[fft + i] = samples[(wStart + i) * ch + c];

            int f = 0;
            for (int offset = 0; offset < padLen && f < frameCount; offset += hop, f++)
            {
                int avail = Math.Min(fft, padLen - offset);
                Array.Clear(re); Array.Clear(im);
                for (int i = 0; i < avail; i++) re[i] = padded[offset + i] * win[i];
                FFT.Compute(re, im);
                int dst = (c * frameCount + f) * fft;
                Array.Copy(re, 0, patch.Re, dst, fft);
                Array.Copy(im, 0, patch.Im, dst, fft);
            }
        }
        ct.ThrowIfCancellationRequested();
        return patch;
    }

    /// <summary>Pastes a captured patch into a new selection: inside frames
    /// receive the patch's complex spectra for the current channel (band-
    /// limited at paste), crossfaded over the outer ~15% of the selection
    /// to hide frame-boundary seams.</summary>
    public static void ApplyPatch(float[] samples, int channels, int sampleRate,
        SpectralPatch patch, double selStart, double selEnd, double freqLo, double freqHi,
        CancellationToken ct = default)
    {
        if (patch.Frames < 2) throw new InvalidOperationException("Patch has too few frames");
        int fft = patch.FftSize;
        EditRegion(samples, channels, sampleRate, selStart, selEnd, freqLo, freqHi,
            (bank, i0, i1, kLo, kHi, binHz, ch) =>
            {
                if (ch >= patch.Channels) return;
                int span = Math.Max(1, i1 - i0);
                int edgeFrames = Math.Max(2, span / 6);
                for (int f = i0; f <= i1; f++)
                {
                    double alpha = (f - i0) / (double)span;
                    int srcF = Math.Clamp((int)(alpha * (patch.Frames - 1)), 0, patch.Frames - 1);
                    double edgeDist = Math.Min(f - i0, i1 - f) / (double)edgeFrames;
                    double w = Math.Clamp(edgeDist, 0.0, 1.0);
                    w = w * w * (3 - 2 * w);
                    if (w <= 0.001) continue;
                    int fo = f * fft;
                    int po = (ch * patch.Frames + srcF) * fft;
                    for (int k = kLo; k <= kHi; k++)
                    {
                        foreach (int kk in new[] { k, fft - k })
                        {
                            if (kk <= 0 || kk >= fft) continue;
                            float pr = patch.Re[po + kk], pi = patch.Im[po + kk];
                            bank.Re[fo + kk] = (float)(bank.Re[fo + kk] * (1 - w) + pr * w);
                            bank.Im[fo + kk] = (float)(bank.Im[fo + kk] * (1 - w) + pi * w);
                        }
                    }
                }
            }, ct);
    }
}

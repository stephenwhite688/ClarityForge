using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;
using AudioForge.DSP.Analysis;

namespace ClarityForge.UI.Audio;

/// <summary>
/// Precomputed magnitude spectrogram for display: mono downmix, STFT at
/// a fixed FFT size with adaptive hop (column count capped), dB-quantized
/// to bytes, plus a thermal-palette colour LUT. Rendering the whole map
/// to a bitmap once keeps pan/zoom repaints cheap — the canvas just
/// DrawImage's the visible source rect.
/// </summary>
public sealed class SpectrogramData : IDisposable
{
    public int FftSize { get; private set; }
    public int Bins { get; private set; }
    public int Columns { get; private set; }
    public int SampleRate { get; private set; }
    public double ColumnSeconds { get; private set; }   // hop / sr
    public double FrequencyPerBin { get; private set; } // sr / fftSize

    private byte[] _sgram = Array.Empty<byte>();        // [col * Bins + bin]
    private Bitmap? _bitmap;
    private readonly Color[] _lut = BuildLut();

    private SpectrogramData() { }

    /// <summary>Computes the spectrogram on a background-friendly path —
    /// call from Task.Run.</summary>
    public static SpectrogramData Compute(Exhibit ex, CancellationToken ct = default)
    {
        const int fftSize = 1024;
        int sr = ex.SampleRate;
        int channels = ex.Channels;
        long frames = ex.TotalFrames;
        if (frames <= 0) throw new InvalidOperationException("Empty exhibit.");

        // Adaptive hop: ~100 cols/sec, capped so memory stays bounded.
        int targetCols = (int)Math.Clamp(frames / sr * 100.0, 512, 12000);
        int hop = Math.Max(fftSize / 4, (int)(frames / (double)targetCols));
        int cols = (int)(frames / hop);
        if (cols < 1) cols = 1;

        var sd = new SpectrogramData
        {
            FftSize = fftSize,
            Bins = fftSize / 2 + 1,
            Columns = cols,
            SampleRate = sr,
            ColumnSeconds = hop / (double)sr,
            FrequencyPerBin = sr / (double)fftSize,
        };
        sd._sgram = new byte[cols * sd.Bins];

        var window = new float[fftSize];
        for (int i = 0; i < fftSize; i++)
            window[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / (fftSize - 1)); // Hann

        var re = new float[fftSize];
        var im = new float[fftSize];
        var mono = new float[fftSize];

        for (int col = 0; col < cols; col++)
        {
            if ((col & 63) == 0) ct.ThrowIfCancellationRequested();
            int start = col * hop;
            for (int i = 0; i < fftSize; i++)
            {
                long f = start + i;
                float v = 0f;
                if (f < frames)
                {
                    if (channels == 1) v = ex.Samples[f];
                    else
                    {
                        // boxcar downmix of the block
                        double acc = 0;
                        for (int c = 0; c < channels; c++) acc += ex.Samples[f * channels + c];
                        v = (float)(acc / channels);
                    }
                }
                mono[i] = v * window[i];
                re[i] = mono[i];
                im[i] = 0f;
            }
            FFT.Compute(re, im);
            int rowBase = col * sd.Bins;
            for (int b = 0; b < sd.Bins; b++)
            {
                float mag = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]) / fftSize;
                float db = 20f * MathF.Log10(mag + 1e-7f);
                // map [-80, 0] dB -> [0, 255]
                int q = (int)((db + 80f) * (255f / 80f));
                sd._sgram[rowBase + b] = (byte)Math.Clamp(q, 0, 255);
            }
        }
        return sd;
    }

    /// <summary>Materialises the colour bitmap once (cols × Bins).</summary>
    public Bitmap GetBitmap()
    {
        if (_bitmap is not null) return _bitmap;
        var bmp = new Bitmap(Columns, Bins, PixelFormat.Format24bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, Columns, Bins),
            ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        int stride = data.Stride;
        var px = new byte[stride * Bins];
        for (int y = 0; y < Bins; y++)
        {
            // bitmap row 0 = top = highest freq bin
            int bin = Bins - 1 - y;
            int rowBase = y * stride;
            for (int x = 0; x < Columns; x++)
            {
                Color c = _lut[_sgram[x * Bins + bin]];
                int o = rowBase + x * 3;
                px[o] = c.B; px[o + 1] = c.G; px[o + 2] = c.R;
            }
        }
        System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, px.Length);
        bmp.UnlockBits(data);
        _bitmap = bmp;
        return bmp;
    }

    /// <summary>Frequency (Hz) at bitmap row y (0 = top = Nyquist).</summary>
    public double RowToFrequency(int y)
        => (Bins - 1 - y) * FrequencyPerBin;

    /// <summary>Bitmap row for a frequency.</summary>
    public int FrequencyToRow(double hz)
        => Math.Clamp(Bins - 1 - (int)(hz / FrequencyPerBin), 0, Bins - 1);

    /// <summary>Column for a time offset in seconds.</summary>
    public int SecondsToColumn(double sec)
        => Math.Clamp((int)(sec / ColumnSeconds), 0, Columns - 1);

    /// <summary>Time at column centre.</summary>
    public double ColumnToSeconds(int col) => (col + 0.5) * ColumnSeconds;

    /// <summary>Quantized dB at (col, bin) — for hover/inspect readouts.</summary>
    public float DbAt(int col, int bin)
        => Math.Clamp(_sgram[col * Bins + bin] / (255f / 80f) - 80f, -80f, 0f);

    private static Color[] BuildLut()
    {
        // Thermal ramp approximating the spec palette:
        // obsidian -> deep blue -> cobalt -> emerald -> near-white.
        var stops = new (float t, Color c)[]
        {
            (0.00f, Color.FromArgb(8, 8, 14)),
            (0.25f, Color.FromArgb(10, 20, 60)),
            (0.50f, Color.FromArgb(20, 80, 160)),
            (0.72f, Color.FromArgb(30, 170, 120)),
            (0.88f, Color.FromArgb(240, 220, 90)),
            (1.00f, Color.FromArgb(255, 255, 255)),
        };
        var lut = new Color[256];
        for (int i = 0; i < 256; i++)
        {
            float t = i / 255f;
            int s = 0;
            while (s < stops.Length - 2 && t > stops[s + 1].t) s++;
            var a = stops[s]; var b = stops[s + 1];
            float u = (t - a.t) / Math.Max(1e-6f, b.t - a.t);
            lut[i] = Color.FromArgb(
                (int)(a.c.R + (b.c.R - a.c.R) * u),
                (int)(a.c.G + (b.c.G - a.c.G) * u),
                (int)(a.c.B + (b.c.B - a.c.B) * u));
        }
        return lut;
    }

    public void Dispose() { _bitmap?.Dispose(); _bitmap = null; }
}

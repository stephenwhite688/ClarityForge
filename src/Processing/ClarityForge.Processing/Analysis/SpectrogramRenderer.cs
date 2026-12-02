using System;
using System.IO;
using System.IO.Compression;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Analysis;

/// <summary>
/// Offline spectrogram renderer for forensic dossiers: STFT magnitude →
/// dB → colour-mapped raster → PNG. Fixed output resolution regardless of
/// input duration (time axis is resampled to <paramref name="width"/>
/// columns), so cost is bounded on long exhibits.
/// </summary>
public static class SpectrogramRenderer
{
    /// <summary>
    /// Renders an interleaved PCM buffer to a PNG spectrogram.
    /// Frequency range 20 Hz – Nyquist, dB range floored at
    /// <paramref name="floorDb"/> below the per-file peak.
    /// </summary>
    public static byte[] RenderPng(
        float[] interleaved, int channels, int sampleRate,
        int width = 1200, int height = 400,
        double floorDbBelowPeak = 80.0)
    {
        if (interleaved.Length == 0 || channels <= 0)
            return Array.Empty<byte>();

        // ---- STFT column count = image width ----
        // (No full-file mono copy: mixdown happens per frame on the fly.)
        long totalFrames = interleaved.Length / channels;
        int nfft = 2048;
        int hop = Math.Max(nfft / 4, (int)(totalFrames / (double)width));
        int numCols = (int)((totalFrames - nfft) / hop) + 1;
        if (numCols < 1) return Array.Empty<byte>();
        if (numCols > width * 2)
        {
            hop = Math.Max(nfft / 4, (int)(totalFrames / (double)(width * 2)));
            numCols = (int)((totalFrames - nfft) / hop) + 1;
        }

        var window = WindowFunctions.GenerateProfile(WindowType.Hann, nfft);
        var re = new float[nfft];
        var im = new float[nfft];
        var mags = new float[width * (nfft / 2 + 1)]; // width columns × bins

        // Resample columns to exactly `width` by picking nearest frame index.
        for (int col = 0; col < width; col++)
        {
            int frameIdx = (int)((long)col * (numCols - 1) / Math.Max(1, width - 1));
            long start = (long)frameIdx * hop;
            Array.Clear(re); Array.Clear(im);
            for (int i = 0; i < nfft; i++)
            {
                long fi = start + i;
                if (fi >= totalFrames) { re[i] = 0; continue; }
                double s = 0;
                long b = fi * channels;
                for (int c = 0; c < channels; c++) s += interleaved[b + c];
                re[i] = (float)(s / channels) * window[i];
            }
            FFT.Compute(re, im);
            int dst = col * (nfft / 2 + 1);
            for (int b = 0; b <= nfft / 2; b++)
                mags[dst + b] = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]);
        }

        // ---- dB + per-file peak normalisation ----
        int bins = nfft / 2 + 1;
        var db = new float[width * bins];
        float peak = 0;
        for (int i = 0; i < mags.Length; i++)
            if (mags[i] > peak) peak = mags[i];
        float floorv = peak * MathF.Pow(10f, (float)(-floorDbBelowPeak / 20.0));
        for (int i = 0; i < mags.Length; i++)
            db[i] = 20f * MathF.Log10(Math.Max(mags[i], floorv));
        float dbMin = 20f * MathF.Log10(floorv);
        float dbMax = 20f * MathF.Log10(Math.Max(peak, 1e-9f));

        // ---- Map to image rows: row 0 = top = high freq ----
        // Image height rows map log-frequency-ish? Linear bins are fine for
        // forensic review; row y covers bins [y*H/height range].
        var rgb = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            // bin range for this row (inverted: top row = highest bin)
            int bHi = bins - 1 - (int)((long)y * bins / height);
            int bLo = bins - 1 - (int)((long)(y + 1) * bins / height);
            if (bLo < 0) bLo = 0;
            if (bHi >= bins) bHi = bins - 1;
            for (int x = 0; x < width; x++)
            {
                // Average dB over the bin range for this column.
                double sum = 0; int cnt = 0;
                int colBase = x * bins;
                for (int b = bLo; b <= bHi; b++) { sum += db[colBase + b]; cnt++; }
                double v = cnt > 0 ? (sum / cnt - dbMin) / Math.Max(1e-6, dbMax - dbMin) : 0;
                v = Math.Clamp(v, 0, 1);
                // Inferno-ish map: black → purple → orange → yellow-white.
                var (cr, cg, cb) = Inferno((float)v);
                int p = (y * width + x) * 3;
                rgb[p] = cr; rgb[p + 1] = cg; rgb[p + 2] = cb;
            }
        }

        return PngEncoder.Encode(width, height, rgb);
    }

    /// <summary>Inferno colour map approximation (0=black … 1=yellow-white).</summary>
    private static (byte r, byte g, byte b) Inferno(float t)
    {
        // Piecewise approximation of the inferno colormap.
        float r = Math.Clamp(1.6f * t - 0.1f, 0, 1);
        float g = Math.Clamp(2.2f * t * t - 0.4f * t, 0, 1);
        float b = Math.Clamp(1.8f * t * t * t - 0.5f, 0, 1);
        // Boost highlights toward white.
        float w = Math.Clamp((t - 0.75f) / 0.25f, 0, 1);
        return ((byte)(255 * Math.Min(1, r + w * 0.4f)),
                (byte)(255 * Math.Min(1, g + w * 0.7f)),
                (byte)(255 * Math.Min(1, b + w * 0.9f)));
    }

    /// <summary>Minimal truecolour PNG encoder (8-bit RGB, zlib IDAT).</summary>
    private static class PngEncoder
    {
        public static byte[] Encode(int width, int height, byte[] rgb)
        {
            using var ms = new MemoryStream();
            // Signature
            ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

            // IHDR
            using (var ihdr = new MemoryStream())
            {
                WriteBE32(ihdr, (uint)width);
                WriteBE32(ihdr, (uint)height);
                ihdr.WriteByte(8);  // bit depth
                ihdr.WriteByte(2);  // colour type RGB
                ihdr.WriteByte(0); ihdr.WriteByte(0); ihdr.WriteByte(0);
                WriteChunk(ms, "IHDR", ihdr.ToArray());
            }

            // IDAT: scanlines each prefixed with filter byte 0
            using (var raw = new MemoryStream())
            {
                int stride = width * 3;
                var line = new byte[stride + 1];
                for (int y = 0; y < height; y++)
                {
                    line[0] = 0;
                    Array.Copy(rgb, y * stride, line, 1, stride);
                    raw.Write(line, 0, line.Length);
                }
                using var z = new MemoryStream();
                using (var ds = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true))
                {
                    raw.Position = 0;
                    ds.Write(raw.GetBuffer(), 0, (int)raw.Length);
                } // dispose writes the zlib trailer
                WriteChunk(ms, "IDAT", z.ToArray());
            }

            WriteChunk(ms, "IEND", Array.Empty<byte>());
            return ms.ToArray();
        }

        private static void WriteBE32(Stream s, uint v)
        {
            s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16));
            s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v);
        }

        private static void WriteChunk(Stream s, string type, byte[] data)
        {
            var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
            var len = new byte[4];
            len[0] = (byte)(data.Length >> 24); len[1] = (byte)(data.Length >> 16);
            len[2] = (byte)(data.Length >> 8); len[3] = (byte)data.Length;
            s.Write(len);
            s.Write(typeBytes);
            s.Write(data);
            // CRC32 over type+data
            var crcBuf = new byte[typeBytes.Length + data.Length];
            Array.Copy(typeBytes, crcBuf, typeBytes.Length);
            Array.Copy(data, 0, crcBuf, typeBytes.Length, data.Length);
            uint crc = Crc32(crcBuf);
            s.WriteByte((byte)(crc >> 24)); s.WriteByte((byte)(crc >> 16));
            s.WriteByte((byte)(crc >> 8)); s.WriteByte((byte)crc);
        }

        private static uint Crc32(byte[] data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in data)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++)
                    crc = (crc >> 1) ^ (0xEDB88320 & (uint)-(int)(crc & 1));
            }
            return ~crc;
        }
    }
}

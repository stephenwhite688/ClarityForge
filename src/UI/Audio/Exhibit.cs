using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AudioForge.Core;
using AudioForge.DSP;
using AudioForge.DSP.Analysis;
using AudioForge.IO;
using AudioForge.IO.Codecs;

namespace ClarityForge.UI.Audio;

/// <summary>
/// A loaded exhibit: decoded PCM plus chain-of-custody metadata. The
/// original file is never modified — edits (spectral attenuation etc.)
/// are applied to the buffer and flushed to a "working copy" WAV that
/// the restoration pipeline then processes.
/// </summary>
public sealed class Exhibit : IDisposable
{
    public string SourcePath { get; private set; } = "";
    public string FileName => Path.GetFileName(SourcePath);
    public int SampleRate { get; private set; }
    public int Channels { get; private set; }
    public long TotalFrames { get; private set; }
    public double DurationSeconds => SampleRate > 0 ? (double)TotalFrames / SampleRate : 0;
    public string Sha256 { get; private set; } = "";
    public string DecoderName { get; private set; } = "";
    public long FileSizeBytes { get; private set; }
    public DateTime LoadedUtc { get; private set; }

    /// <summary>Interleaved float PCM of the working copy (starts as a
    /// decode of the source; edits mutate this).</summary>
    public float[] Samples { get; private set; } = Array.Empty<float>();

    /// <summary>Path of the working-copy WAV, or null when unmodified.</summary>
    public string? WorkingCopyPath { get; private set; }
    public bool IsDirty => WorkingCopyPath is not null || _dirty;
    private bool _dirty;

    public string MonitorPath => WorkingCopyPath ?? SourcePath;

    private Exhibit() { }

    public static async Task<Exhibit> LoadAsync(string path, CancellationToken ct = default)
    {
        var ex = new Exhibit { SourcePath = Path.GetFullPath(path), LoadedUtc = DateTime.UtcNow };
        ex.FileSizeBytes = new FileInfo(path).Length;
        ex.Sha256 = await Sha256FileAsync(path, ct);

        using var stream = await CodecManager.ReadAsync(path, ct);
        ex.SampleRate = stream.SampleRate;
        ex.Channels = stream.Channels;
        ex.TotalFrames = stream.TotalFrames;
        ex.DecoderName = CodecManager.GetCodecForExtension(path)?.Name ?? "?";

        if (ex.TotalFrames <= 0 || ex.TotalFrames > int.MaxValue / Math.Max(1, ex.Channels))
            throw new NotSupportedException($"File too large: {ex.TotalFrames} frames.");

        var buf = new float[(int)(ex.TotalFrames * ex.Channels)];
        int filled = 0;
        var scratch = new float[1 << 18];
        while (filled < buf.Length)
        {
            ct.ThrowIfCancellationRequested();
            int frames = stream.ReadFramesInto(scratch,
                Math.Min(scratch.Length / ex.Channels, (buf.Length - filled) / ex.Channels));
            if (frames <= 0) break;
            Array.Copy(scratch, 0, buf, filled, frames * ex.Channels);
            filled += frames * ex.Channels;
        }
        if (filled < buf.Length) Array.Resize(ref buf, filled);
        ex.Samples = buf;
        ex.TotalFrames = filled / ex.Channels;
        return ex;
    }

    /// <summary>Applies a linear gain (dB) over [startFrame, endFrame) with
    /// raised-cosine edges, marks the exhibit dirty. Caller should invoke
    /// <see cref="FlushWorkingCopyAsync"/> (or rely on run-time flush).</summary>
    public void ApplyGainRegion(double startSec, double endSec, double gainDb)
    {
        if (gainDb >= 0) return;
        int sr = SampleRate;
        int s = Math.Clamp((int)(startSec * sr), 0, (int)TotalFrames);
        int e = Math.Clamp((int)(endSec * sr), s, (int)TotalFrames);
        if (e <= s) return;
        float gain = (float)Math.Pow(10.0, gainDb / 20.0);
        int edge = Math.Min((e - s) / 4, sr / 50); // ~20 ms max edge
        for (int i = s; i < e; i++)
        {
            double t = i - s;
            double w = 1.0;
            if (t < edge) w = 0.5 - 0.5 * Math.Cos(Math.PI * t / edge);
            else if (e - i <= edge) w = 0.5 - 0.5 * Math.Cos(Math.PI * (e - i) / edge);
            float g = 1f + (gain - 1f) * (float)w;
            for (int c = 0; c < Channels; c++)
                Samples[i * Channels + c] *= g;
        }
        _dirty = true;
    }

    /// <summary>Spectral attenuation: STFT → scale bins inside
    /// [freqLowHz, freqHighHz] × [startSec, endSec] by gainDb with cosine
    /// edges in both domains → ISTFT/OLA back into the working buffer.
    /// This is the interactive spectral-editor "attenuate" operation —
    /// unlike <see cref="ApplyGainRegion"/> it is frequency-selective.</summary>
    public void ApplySpectralAttenuation(double startSec, double endSec,
        double freqLowHz, double freqHighHz, double gainDb)
    {
        if (gainDb >= 0) return;
        int sr = SampleRate;
        double nyq = sr / 2.0;
        double fLo = Math.Max(0, Math.Min(freqLowHz, nyq));
        double fHi = Math.Max(fLo, Math.Min(freqHighHz, nyq));
        if (fHi - fLo < sr / 4096.0 * 2) { ApplyGainRegion(startSec, endSec, gainDb); return; }

        const int fftSize = 4096;
        int pad = fftSize;
        int s = Math.Max(0, (int)(startSec * sr) - pad);
        int e = Math.Min((int)TotalFrames, (int)(endSec * sr) + pad);
        if (e <= s) return;
        int frames = e - s;
        int n = frames * Channels;
        var region = new float[n];
        Array.Copy(Samples, s * Channels, region, 0, n);

        double edgeSec = Math.Min(0.05, Math.Max(0.005, (endSec - startSec) / 8));
        var mod = new AttenuationModifier(startSec, endSec, edgeSec,
            fLo, fHi, (float)Math.Pow(10.0, gainDb / 20.0), sr, fftSize,
            regionStartSec: (double)s / sr);
        var output = new float[n];
        Stft.ProcessInterleaved(region, output, Channels, mod, sr, fftSize, 0, WindowType.Hann);
        Array.Copy(output, 0, Samples, s * Channels, n);
        _dirty = true;
    }

    /// <summary>Harmonic comb edit: STFT → attenuate (or boost) only the
    /// bins near each harmonic k·f0 that falls inside
    /// [freqLowHz, freqHighHz] × [startSec, endSec], leaving the
    /// inter-harmonic gaps untouched → ISTFT/OLA. Used by the canvas
    /// comb brush to lift or suppress a voice/motor across all its
    /// partials at once. gainDb may be negative (suppress) or positive
    /// (lift, capped at +12 dB).</summary>
    public void ApplyCombAttenuation(double startSec, double endSec,
        double f0Hz, double toothHalfWidthRatio,
        double freqLowHz, double freqHighHz, double gainDb)
    {
        if (Math.Abs(gainDb) < 0.01 || f0Hz <= 0) return;
        gainDb = Math.Clamp(gainDb, -60.0, 12.0);
        int sr = SampleRate;
        double nyq = sr / 2.0;
        double fLo = Math.Max(0, Math.Min(freqLowHz, nyq));
        double fHi = Math.Max(fLo, Math.Min(freqHighHz, nyq));
        double halfW = Math.Max(f0Hz * toothHalfWidthRatio, sr / 4096.0);
        // teeth that intersect the selection's frequency range
        var teeth = new List<double>();
        for (int k = 1; k * f0Hz - halfW < fHi && k * f0Hz + halfW > fLo; k++)
        {
            double c = k * f0Hz;
            if (c - halfW < fHi && c + halfW > fLo && c < nyq) teeth.Add(c);
        }
        if (teeth.Count == 0) { ApplyGainRegion(startSec, endSec, Math.Min(gainDb, 0)); return; }

        const int fftSize = 4096;
        int pad = fftSize;
        int s = Math.Max(0, (int)(startSec * sr) - pad);
        int e = Math.Min((int)TotalFrames, (int)(endSec * sr) + pad);
        if (e <= s) return;
        int frames = e - s;
        int n = frames * Channels;
        var region = new float[n];
        Array.Copy(Samples, s * Channels, region, 0, n);

        double edgeSec = Math.Min(0.05, Math.Max(0.005, (endSec - startSec) / 8));
        var mod = new CombModifier(startSec, endSec, edgeSec,
            teeth, halfW, (float)Math.Pow(10.0, gainDb / 20.0), sr, fftSize,
            regionStartSec: (double)s / sr);
        var output = new float[n];
        Stft.ProcessInterleaved(region, output, Channels, mod, sr, fftSize, 0, WindowType.Hann);
        Array.Copy(output, 0, Samples, s * Channels, n);
        _dirty = true;
    }

    /// <summary>Comb-teeth spectral gain: per-bin mask = max over harmonic
    /// teeth of a smooth tooth profile; inter-harmonic bins get unity.</summary>
    private sealed class CombModifier : ISpectralModifier
    {
        private readonly double _t0, _t1, _edge, _gain, _binHz, _trans, _regionStartSec;
        private readonly float[] _toothMask;   // per non-negative-freq bin

        public CombModifier(double t0, double t1, double edgeSec,
            IReadOnlyList<double> teeth, double halfWidth,
            float gain, int sampleRate, int fftSize, double regionStartSec = 0)
        {
            _t0 = t0; _t1 = t1; _edge = edgeSec;
            _gain = gain;
            _binHz = (double)sampleRate / fftSize;
            _trans = Math.Max(2 * _binHz, halfWidth * 0.3);
            _regionStartSec = regionStartSec;

            int half = fftSize / 2 + 1;
            _toothMask = new float[half];
            for (int k = 0; k < half; k++)
            {
                double f = k * _binHz;
                double best = 0;
                foreach (var c in teeth)
                {
                    double d = Math.Abs(f - c);
                    if (d >= halfWidth + _trans) continue;
                    double w = 1 - Sstep((d - halfWidth) / _trans);
                    if (w > best) best = w;
                }
                _toothMask[k] = (float)best;
            }
        }

        private static double Sstep(double x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            double t = _regionStartSec + timeSeconds;
            double wT;
            if (_edge <= 0) wT = (t >= _t0 && t <= _t1) ? 1 : 0;
            else
            {
                double rise = (_t0 - _edge <= t && t < _t0) ? (t - (_t0 - _edge)) / _edge : (t >= _t0 ? 1 : 0);
                double fall = (t > _t1 && t <= _t1 + _edge) ? ((_t1 + _edge) - t) / _edge : (t <= _t1 ? 1 : 0);
                wT = Sstep(Math.Min(rise, fall));
            }
            if (wT <= 1e-4) return;

            int half = re.Length / 2;
            for (int k = 0; k < re.Length; k++)
            {
                int kb = Math.Min(k, re.Length - k);
                double wF = _toothMask[kb];
                if (wF <= 1e-4) continue;
                double g = 1 + (_gain - 1) * wT * wF;
                re[k] = (float)(re[k] * g);
                im[k] = (float)(im[k] * g);
            }
        }
    }

    /// <summary>Per-frame spectral gain: separable smooth time-window ×
    /// smooth frequency-band mask, applied to every channel identically.</summary>
    private sealed class AttenuationModifier : ISpectralModifier
    {
        private readonly double _t0, _t1, _edge, _fLo, _fHi, _gain, _binHz, _trans;
        private readonly double _regionStartSec;

        public AttenuationModifier(double t0, double t1, double edgeSec,
            double fLo, double fHi, float gain, int sampleRate, int fftSize,
            double regionStartSec = 0)
        {
            _t0 = t0; _t1 = t1; _edge = edgeSec;
            _fLo = fLo; _fHi = fHi; _gain = gain;
            _binHz = (double)sampleRate / fftSize;
            _trans = Math.Max(2 * _binHz, (_fHi - _fLo) * 0.15);
            _regionStartSec = regionStartSec;
        }

        private static double Sstep(double x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            double t = _regionStartSec + timeSeconds;
            double wT;
            if (_edge <= 0) wT = (t >= _t0 && t <= _t1) ? 1 : 0;
            else
            {
                double rise = (_t0 - _edge <= t && t < _t0) ? (t - (_t0 - _edge)) / _edge : (t >= _t0 ? 1 : 0);
                double fall = (t > _t1 && t <= _t1 + _edge) ? ((_t1 + _edge) - t) / _edge : (t <= _t1 ? 1 : 0);
                wT = Sstep(Math.Min(rise, fall));
            }
            if (wT <= 1e-4) return;

            int half = re.Length / 2;
            for (int k = 0; k < re.Length; k++)
            {
                int kb = Math.Min(k, re.Length - k);          // mirror for negative freqs
                double f = kb * _binHz;
                double wF = Sstep((f - (_fLo - _trans / 2)) / _trans)
                          * (1 - Sstep((f - (_fHi + _trans / 2)) / _trans));
                double g = 1 + (_gain - 1) * wT * wF;
                if (g < 0.9999)
                {
                    re[k] = (float)(re[k] * g);
                    im[k] = (float)(im[k] * g);
                }
            }
        }
    }

    /// <summary>Reverses the time region [startSec, endSec) in place with
    /// ~10 ms raised-cosine edge blends against the original orientation
    /// so the joins don't click. Marks the exhibit dirty.</summary>
    public void ApplyReverseRegion(double startSec, double endSec)
    {
        int sr = SampleRate;
        int s = Math.Clamp((int)(startSec * sr), 0, (int)TotalFrames);
        int e = Math.Clamp((int)(endSec * sr), s + 2, (int)TotalFrames);
        int len = e - s;
        if (len < 4) return;
        int edge = Math.Min(len / 4, sr / 100);   // ≤10 ms
        int ch = Channels;
        var tmp = new float[len * ch];
        for (int i = 0; i < len; i++)
            for (int c = 0; c < ch; c++)
                tmp[i * ch + c] = Samples[(e - 1 - i) * ch + c];
        for (int i = 0; i < len; i++)
        {
            double wIn = i < edge ? (double)i / edge : 1.0;          // fade orig→rev at start
            double wOut = i >= len - edge ? (double)(len - 1 - i) / edge : 1.0; // fade rev→orig at end
            double w = Math.Min(wIn, wOut);
            for (int c = 0; c < ch; c++)
            {
                int idx = (s + i) * ch + c;
                Samples[idx] = (float)(Samples[idx] * (1 - w) + tmp[i * ch + c] * w);
            }
        }
        _dirty = true;
    }

    /// <summary>Deletes the region: gain to -100 dB with cosine edges.</summary>
    public void ApplyDeleteRegion(double startSec, double endSec)
        => ApplyGainRegion(startSec, endSec, -100.0);

    /// <summary>Writes processed interleaved PCM back over
    /// [startFrame, endFrame) with raised-cosine edge blends against the
    /// unprocessed audio so region boundaries don't click. Marks dirty —
    /// caller flushes the working copy afterwards.</summary>
    public void CommitRegion(int startFrame, int endFrame, float[] processed)
    {
        int ch = Channels;
        int len = endFrame - startFrame;
        if (len <= 0 || processed.Length != len * ch)
            throw new ArgumentException("processed buffer length mismatch");
        if (len < 8)
        {
            Array.Copy(processed, 0, Samples, startFrame * ch, processed.Length);
            _dirty = true;
            return;
        }
        int edge = Math.Max(1, Math.Min(len / 4, SampleRate / 100));   // ≤10 ms
        for (int i = 0; i < len; i++)
        {
            double wIn = i < edge ? (double)i / edge : 1.0;
            double wOut = i >= len - edge ? (double)(len - 1 - i) / edge : 1.0;
            double w = Math.Min(wIn, wOut);
            int dst = (startFrame + i) * ch;
            for (int c = 0; c < ch; c++)
                Samples[dst + c] = (float)(Samples[dst + c] * (1 - w) + processed[i * ch + c] * w);
        }
        _dirty = true;
    }

    /// <summary>Writes the current buffer to the working-copy WAV (next to
    /// the output dir is the caller's problem — we use a temp-adjacent path
    /// under the source's directory).</summary>
    public async Task<string> FlushWorkingCopyAsync(CancellationToken ct = default)
    {
        string dir = Path.Combine(Path.GetDirectoryName(SourcePath)!, ".clarityforge");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir,
            Path.GetFileNameWithoutExtension(SourcePath) + ".working.wav");

        long cursor = 0;
        long total = TotalFrames;
        var stream = AudioStream.CreateStreaming(SampleRate, Channels, total,
            (dest, count) =>
            {
                long remaining = total - cursor;
                int frames = (int)Math.Min(count, remaining);
                if (frames <= 0) return 0;
                Array.Copy(Samples, (int)(cursor * Channels), dest, 0, frames * Channels);
                cursor += frames;
                return frames;
            });
        await new WavCodec().WriteAsync(path, stream, null, 32, false,
            AudioForge.IO.DitherMode.Tpdf, ct);
        WorkingCopyPath = path;
        _dirty = false;
        return path;
    }

    /// <summary>Renders a duration-preserving pitch-down monitor copy for the
    /// sub-harmonic translator: pitch divided by <paramref name="division"/>
    /// (2/4/8) via WSOLA, written as a WAV under .clarityforge/.</summary>
    public async Task<string> RenderSubHarmonicAsync(int division,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (division is not (2 or 4 or 8))
            throw new ArgumentOutOfRangeException(nameof(division), "division must be 2, 4 or 8");
        double factor = 1.0 / division;
        string dir = Path.Combine(Path.GetDirectoryName(SourcePath)!, ".clarityforge");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir,
            $"{Path.GetFileNameWithoutExtension(SourcePath)}.sub{division}.wav");

        var parts = await Task.Run(() =>
        {
            var node = new AudioForge.DSP.TimeStretchNode(SampleRate, Channels);
            node.Prepare(new AudioFormat(SampleRate, Channels, isFloat: true, bitsPerSample: 32));
            node.TrySetParameter("pitch.factor", (float)factor);
            node.TrySetParameter("time.stretch", 1f); // duration preserved

            var chunks = new List<float[]>();
            const int chunkFrames = 65536;
            long cursor = 0;
            while (cursor < TotalFrames)
            {
                ct.ThrowIfCancellationRequested();
                int frames = (int)Math.Min(chunkFrames, TotalFrames - cursor);
                var chunk = new float[frames * Channels];
                Array.Copy(Samples, (int)(cursor * Channels), chunk, 0, chunk.Length);
                chunks.Add(node.ProcessBlock(chunk, frames));
                cursor += frames;
                progress?.Report((int)(cursor * 100 / TotalFrames));
            }
            chunks.Add(node.Flush());
            return chunks;
        }, ct);

        long totalSamples = parts.Sum(p => (long)p.Length);
        if (totalSamples > int.MaxValue)
            throw new InvalidOperationException("Rendered audio too large");
        var all = new float[(int)totalSamples];
        int off = 0;
        foreach (var p in parts) { Array.Copy(p, 0, all, off, p.Length); off += p.Length; }

        long cursor2 = 0; long total = totalSamples / Channels;
        var stream = AudioStream.CreateStreaming(SampleRate, Channels, total,
            (dest, count) =>
            {
                long remaining = total - cursor2;
                int frames = (int)Math.Min(count, remaining);
                if (frames <= 0) return 0;
                Array.Copy(all, (int)(cursor2 * Channels), dest, 0, frames * Channels);
                cursor2 += frames;
                return frames;
            });
        await new WavCodec().WriteAsync(path, stream, null, 32, false,
            AudioForge.IO.DitherMode.Tpdf, ct);
        return path;
    }

    /// <summary>Path the pipeline should read: working copy if flushed,
    /// else the pristine source.</summary>
    public async Task<string> EnsureRunnablePathAsync(CancellationToken ct = default)
        => IsDirty ? await FlushWorkingCopyAsync(ct) : MonitorPath;

    public void ResetWorkingCopy()
    {
        WorkingCopyPath = null;
        _dirty = false;
    }

    /// <summary>Extracts a time range as a standalone WAV (noise-print capture).</summary>
    public async Task<string> ExportRegionAsync(string outPath, double startSec, double endSec,
        CancellationToken ct = default)
    {
        int sr = SampleRate;
        int s = Math.Clamp((int)(startSec * sr), 0, (int)TotalFrames);
        int e = Math.Clamp((int)(endSec * sr), s, (int)TotalFrames);
        int n = (e - s) * Channels;
        var region = new float[n];
        Array.Copy(Samples, s * Channels, region, 0, n);
        long cursor = 0; long total = e - s;
        var stream = AudioStream.CreateStreaming(SampleRate, Channels, total,
            (dest, count) =>
            {
                long remaining = total - cursor;
                int frames = (int)Math.Min(count, remaining);
                if (frames <= 0) return 0;
                Array.Copy(region, (int)(cursor * Channels), dest, 0, frames * Channels);
                cursor += frames;
                return frames;
            });
        await new WavCodec().WriteAsync(outPath, stream, null, 32, false,
            AudioForge.IO.DitherMode.Tpdf, ct);
        return outPath;
    }

    private static async Task<string> Sha256FileAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public void Dispose() { /* managed buffers only */ }
}

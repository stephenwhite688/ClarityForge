using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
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

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AudioForge.Analysis;
using AudioForge.IO;
using AudioForge.IO.Codecs;

namespace ClarityForge.Processing;

/// <summary>Progress stage reported during a pipeline run.</summary>
public enum PipelineStage
{
    Reading,
    Analysing,
    Processing,
    Writing,
    Complete,
}

/// <summary>Progress notification for UI/CLI consumers.</summary>
public sealed record PipelineProgress(PipelineStage Stage, string Message, double Fraction);

/// <summary>
/// Orchestrates a restoration run: decode → forensic analysis →
/// process chain → re-analysis → encode → forensic report.
/// </summary>
public sealed class RestorationPipeline
{
    private readonly RestorationOptions _options;

    public RestorationPipeline(RestorationOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Runs the full pipeline on one file.
    /// </summary>
    /// <returns>The forensic report describing the run.</returns>
    public async Task<ForensicReport> RunAsync(
        string inputPath, string outputPath,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(inputPath))
            throw new FileNotFoundException("Input file not found.", inputPath);

        string inputSha = await Sha256FileAsync(inputPath, cancellationToken);
        var trust = CodecManager.GetTrustForFile(inputPath);
        var readCodec = CodecManager.GetCodecForExtension(inputPath);
        if (readCodec is null || !readCodec.CanRead)
            throw new NotSupportedException($"No readable codec for: {inputPath}");

        progress?.Report(new(PipelineStage.Reading, "Decoding input", 0));

        var (samples, channels, sampleRate, totalFrames) =
            await ReadAllSamplesAsync(inputPath, cancellationToken);

        progress?.Report(new(PipelineStage.Analysing, "Pre-analysis", 0.1));
        var before = Snapshot(samples, channels, sampleRate, cancellationToken);

        var report = new ForensicReport
        {
            InputPath = Path.GetFullPath(inputPath),
            InputSha256 = inputSha,
            DecoderName = trust?.CodecName,
            DecoderBackend = trust?.Backend,
            DecoderVerified = trust?.VerifiedDecoder,
            SampleRate = sampleRate,
            Channels = channels,
            DurationSeconds = (double)totalFrames / sampleRate,
            OutputPath = Path.GetFullPath(outputPath),
            OutputSha256 = "",
            OutputCodec = null,
            Before = before,
        };

        // ---- Process chain (fixed order) ----
        var processors = new (IAudioProcessor? Proc, string Stage)[]
        {
            (_options.Declip, "declip"),
            (_options.Declick, "declick"),
            (_options.Dehum, "dehum"),
            (_options.Loudness, "loudnorm"),
        };

        int step = 0, totalSteps = processors.Count(p => p.Proc is not null);
        foreach (var (proc, _) in processors)
        {
            if (proc is null) continue;
            step++;
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new(PipelineStage.Processing,
                $"{proc.Name} ({step}/{totalSteps})", 0.2 + 0.5 * step / Math.Max(1, totalSteps)));

            try
            {
                var stats = proc.Process(samples, channels, sampleRate, cancellationToken);
                report.Chain.Add(new ProcessRecord { Id = proc.Id, Name = proc.Name, Stats = stats });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Warnings.Add($"{proc.Name} failed: {ex.Message}");
                report.Chain.Add(new ProcessRecord
                {
                    Id = proc.Id, Name = proc.Name,
                    Stats = new Dictionary<string, object?> { ["error"] = ex.Message },
                });
            }
        }

        progress?.Report(new(PipelineStage.Analysing, "Post-analysis", 0.72));
        report.After = Snapshot(samples, channels, sampleRate, cancellationToken);

        // ---- Encode ----
        progress?.Report(new(PipelineStage.Writing, "Writing output", 0.8));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        var outCodec = CodecManager.GetCodecForExtension(outputPath);
        if (outCodec is null || !outCodec.CanWrite)
            throw new NotSupportedException($"No writable codec for: {outputPath}");

        var outStream = CreateOutputStream(samples, channels, sampleRate, totalFrames);
        await outCodec.WriteAsync(outputPath, outStream, cancellationToken);
        report.OutputCodec = outCodec.Name;

        report.OutputSha256 = await Sha256FileAsync(outputPath, cancellationToken);
        progress?.Report(new(PipelineStage.Complete, "Done", 1.0));
        return report;
    }

    /// <summary>Decodes a file fully into an interleaved float buffer.</summary>
    private static async Task<(float[] Samples, int Channels, int SampleRate, long TotalFrames)>
        ReadAllSamplesAsync(string path, CancellationToken ct)
    {
        using var stream = await CodecManager.ReadAsync(path, ct);
        int channels = stream.Channels;
        int sampleRate = stream.SampleRate;
        long totalFrames = stream.TotalFrames;

        if (totalFrames <= 0 || totalFrames > int.MaxValue / channels)
            throw new NotSupportedException(
                $"File too large for in-memory processing: {totalFrames} frames.");

        var buffer = new float[(int)(totalFrames * channels)];
        int filled = 0;
        var scratch = new float[1 << 18]; // frames per read
        while (filled < buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            int frames = stream.ReadFramesInto(scratch,
                Math.Min(scratch.Length / channels, (buffer.Length - filled) / channels));
            if (frames <= 0) break;
            Array.Copy(scratch, 0, buffer, filled, frames * channels);
            filled += frames * channels;
        }
        if (filled < buffer.Length)
            Array.Resize(ref buffer, filled);
        return (buffer, channels, sampleRate, totalFrames);
    }

    /// <summary>Wraps a processed buffer as a readable AudioStream for encoders.</summary>
    private static AudioStream CreateOutputStream(
        float[] samples, int channels, int sampleRate, long totalFrames)
    {
        long cursor = 0;
        return AudioStream.CreateStreaming(
            sampleRate, channels, totalFrames,
            (dest, count) =>
            {
                long remaining = totalFrames - cursor;
                int frames = (int)Math.Min(count, remaining);
                if (frames <= 0) return 0;
                Array.Copy(samples, (int)(cursor * channels), dest, 0, frames * channels);
                cursor += frames;
                return frames;
            });
    }

    private static AnalysisSnapshot Snapshot(
        float[] samples, int channels, int sampleRate, CancellationToken ct)
    {
        var snap = new AnalysisSnapshot();
        try
        {
            var loud = ForensicAnalysis.MeasureLoudness(samples, channels, sampleRate, ct);
            snap.IntegratedLufs = double.IsNaN(loud.IntegratedLufs) ? null : loud.IntegratedLufs;
            snap.MaxShortTermLufs = double.IsNaN(loud.MaxShortTermLufs) ? null : loud.MaxShortTermLufs;
            snap.LraLufs = double.IsNaN(loud.LraLufs) ? null : loud.LraLufs;
            snap.TruePeakDbTp = double.IsNegativeInfinity(loud.TruePeakDbTp) ? null : loud.TruePeakDbTp;
            snap.SamplePeakDbfs = double.IsNegativeInfinity(loud.SamplePeakDbfs) ? null : loud.SamplePeakDbfs;
        }
        catch { /* measurement failure is not fatal to the report */ }

        try
        {
            var hum = ForensicAnalysis.DetectHum(samples, channels, sampleRate);
            snap.HumFundamentalHz = hum.FundamentalHz > 0 ? hum.FundamentalHz : null;
            snap.HumConfidence = hum.Confidence > 0 ? hum.Confidence : null;
            snap.HumHarmonics = hum.HarmonicCount;
        }
        catch { }

        try
        {
            var clips = ForensicAnalysis.MeasureClipping(samples, channels);
            snap.ClippedSamples = clips.ClippedSamples;
            snap.LongestClipRunFrames = clips.LongestRunFrames;
        }
        catch { }

        try
        {
            snap.NoiseFloorDb = ForensicAnalysis.MeasureNoiseFloorDb(samples, channels, sampleRate);
        }
        catch { }

        return snap;
    }

    private static async Task<string> Sha256FileAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

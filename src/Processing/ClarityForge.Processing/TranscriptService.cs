using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Whisper.net;
using Whisper.net.Ggml;

namespace ClarityForge.Processing;

/// <summary>One timestamped transcript segment.</summary>
public sealed record TranscriptSegment(double StartSec, double EndSec, string Text);

/// <summary>Full transcription result with provenance.</summary>
public sealed class TranscriptResult
{
    public required string ModelPath { get; init; }
    public required string ModelName { get; init; }
    public required string Language { get; init; }
    public required double SourceSampleRate { get; init; }
    public required double DurationSec { get; init; }
    public required IReadOnlyList<TranscriptSegment> Segments { get; init; }
    public string PlainText => string.Join(' ', Segments.Select(s => s.Text.Trim()));
}

/// <summary>
/// Offline speech-to-text via whisper.cpp (through Whisper.net, MIT).
/// Fully local — no audio ever leaves the machine, which is a forensic
/// requirement. Models are ggml binaries downloaded once into
/// %LOCALAPPDATA%\ClarityForge\models (or CF_WHISPER_MODEL env override).
/// </summary>
public static class TranscriptService
{
    public const int WhisperSampleRate = 16000;

    /// <summary>Directory where ggml models are cached.</summary>
    public static string ModelDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ClarityForge", "models");

    /// <summary>Resolves an existing model path, or null if none found.
    /// Order: CF_WHISPER_MODEL env → models dir scan for the requested
    /// type → any ggml-*.bin in the dir.</summary>
    public static string? ResolveModelPath(GgmlType type)
    {
        var env = Environment.GetEnvironmentVariable("CF_WHISPER_MODEL");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var wanted = $"ggml-{ModelFileName(type)}";
        if (Directory.Exists(ModelDir))
        {
            var exact = Directory.GetFiles(ModelDir, wanted + "*.bin")
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (exact is not null) return exact;
            var any = Directory.GetFiles(ModelDir, "ggml-*.bin")
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (any is not null) return any;
        }
        return null;
    }

    /// <summary>Returns a usable model path, downloading the requested
    /// ggml type first if necessary.</summary>
    public static async Task<string> EnsureModelAsync(GgmlType type,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var existing = ResolveModelPath(type);
        if (existing is not null) return existing;

        Directory.CreateDirectory(ModelDir);
        var dest = Path.Combine(ModelDir, $"ggml-{ModelFileName(type)}.bin");
        progress?.Report($"Downloading Whisper model ({ModelFileName(type)})…");
        await using (var net = await WhisperGgmlDownloader.Default
            .GetGgmlModelAsync(type, QuantizationType.NoQuantization, ct)
            .ConfigureAwait(false))
        await using (var file = File.Create(dest + ".part"))
        {
            await net.CopyToAsync(file, ct).ConfigureAwait(false);
        }
        File.Move(dest + ".part", dest, overwrite: true);
        return dest;
    }

    /// <summary>Transcribes interleaved PCM to timestamped segments.
    /// The processor is built per call — whisper.cpp contexts are
    /// heavyweight and this keeps the service stateless.</summary>
    public static async Task<TranscriptResult> TranscribeAsync(
        float[] samples, int channels, int sampleRate,
        GgmlType modelType = GgmlType.BaseEn, string language = "en",
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (samples.Length == 0) throw new ArgumentException("empty audio", nameof(samples));
        if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));

        // downmix to mono
        int frames = samples.Length / channels;
        var mono = new float[frames];
        if (channels == 1) Array.Copy(samples, mono, frames);
        else
            for (int i = 0; i < frames; i++)
            {
                double acc = 0;
                for (int c = 0; c < channels; c++) acc += samples[i * channels + c];
                mono[i] = (float)(acc / channels);
            }

        var pcm16k = ResampleTo16k(mono, sampleRate);
        progress?.Report($"Resampled {sampleRate}→{WhisperSampleRate} Hz mono " +
            $"({frames / (double)sampleRate:F1}s)");

        var modelPath = await EnsureModelAsync(modelType, progress, ct).ConfigureAwait(false);
        var modelName = Path.GetFileName(modelPath);
        progress?.Report($"Model: {modelName}");

        var segments = new List<TranscriptSegment>();
        using var factory = WhisperFactory.FromPath(modelPath);
        var builder = factory.CreateBuilder().WithLanguage(language);
        using var processor = builder.Build();

        await foreach (var seg in processor.ProcessAsync(pcm16k, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var text = seg.Text?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            segments.Add(new TranscriptSegment(
                seg.Start.TotalSeconds, seg.End.TotalSeconds, text));
            progress?.Report($"[{seg.Start:mm\\:ss}] {text}");
        }

        return new TranscriptResult
        {
            ModelPath = modelPath,
            ModelName = modelName,
            Language = language,
            SourceSampleRate = sampleRate,
            DurationSec = frames / (double)sampleRate,
            Segments = segments,
        };
    }

    /// <summary>Windowed-sinc resampler to 16 kHz mono. Blackman-windowed,
    /// ~96 taps, normalised — adequate for speech (Whisper bandlimits
    /// internally anyway).</summary>
    public static float[] ResampleTo16k(float[] mono, int srcRate)
    {
        if (srcRate == WhisperSampleRate) return mono;
        double ratio = (double)srcRate / WhisperSampleRate;
        int outLen = Math.Max(1, (int)Math.Round(mono.Length / ratio));
        var dst = new float[outLen];
        const int half = 48;
        double fc = Math.Min(1.0, (double)WhisperSampleRate / srcRate) * 0.95;

        for (int i = 0; i < outLen; i++)
        {
            double pos = i * ratio;
            int c = (int)Math.Floor(pos);
            double sum = 0, wsum = 0;
            int j0 = Math.Max(0, c - half), j1 = Math.Min(mono.Length - 1, c + half);
            for (int j = j0; j <= j1; j++)
            {
                double d = (j - pos) * fc;
                double sinc = Math.Abs(d) < 1e-9 ? 1.0 : Math.Sin(Math.PI * d) / (Math.PI * d);
                double u = (j - c + half) / (double)(2 * half);
                double win = 0.42 - 0.5 * Math.Cos(2 * Math.PI * u) + 0.08 * Math.Cos(4 * Math.PI * u);
                double h = sinc * win;
                if (Math.Abs(h) < 1e-5) continue;
                sum += mono[j] * h;
                wsum += h;
            }
            dst[i] = wsum > 1e-9 ? (float)(sum / wsum) : 0f;
        }
        return dst;
    }

    private static string ModelFileName(GgmlType type) => type switch
    {
        GgmlType.Tiny => "tiny",
        GgmlType.TinyEn => "tiny.en",
        GgmlType.Base => "base",
        GgmlType.BaseEn => "base.en",
        GgmlType.Small => "small",
        GgmlType.SmallEn => "small.en",
        GgmlType.Medium => "medium",
        GgmlType.MediumEn => "medium.en",
        GgmlType.LargeV1 => "large-v1",
        GgmlType.LargeV2 => "large-v2",
        GgmlType.LargeV3 => "large-v3",
        GgmlType.LargeV3Turbo => "large-v3-turbo",
        _ => type.ToString().ToLowerInvariant(),
    };
}

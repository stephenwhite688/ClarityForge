using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Whisper.net;
using Whisper.net.Ggml;

namespace ClarityForge.Processing;

/// <summary>
/// Speech-region detection via Silero VAD (ggml, through Whisper.net).
/// Model (~2 MB) downloads on demand into the shared models dir —
/// same pattern as the Whisper ASR model. Fully offline.
/// </summary>
public static class VadService
{
    public const int VadSampleRate = 16000;
    private const SileroVadType ModelType = SileroVadType.V6_2_0;
    private const string ModelFileName = "ggml-silero-v6.2.0.bin";

    /// <summary>Existing VAD model path, or null.</summary>
    public static string? ResolveModelPath()
    {
        var env = Environment.GetEnvironmentVariable("CF_VAD_MODEL");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        if (Directory.Exists(TranscriptService.ModelDir))
        {
            var exact = Path.Combine(TranscriptService.ModelDir, ModelFileName);
            if (File.Exists(exact)) return exact;
            var any = Directory.GetFiles(TranscriptService.ModelDir, "ggml-silero-*.bin")
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (any is not null) return any;
        }
        return null;
    }

    /// <summary>Returns a usable VAD model path, downloading if needed.</summary>
    public static async Task<string> EnsureModelAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var existing = ResolveModelPath();
        if (existing is not null) return existing;

        Directory.CreateDirectory(TranscriptService.ModelDir);
        var dest = Path.Combine(TranscriptService.ModelDir, ModelFileName);
        progress?.Report("Downloading Silero VAD model…");
        await using (var net = await WhisperGgmlDownloader.Default
            .GetGgmlSileroVadModelAsync(ModelType, ct).ConfigureAwait(false))
        await using (var file = File.Create(dest + ".part"))
        {
            await net.CopyToAsync(file, ct).ConfigureAwait(false);
        }
        File.Move(dest + ".part", dest, overwrite: true);
        return dest;
    }

    /// <summary>Detects speech regions in interleaved PCM. Returns
    /// (startSec, endSec) pairs on the source timeline. Best-effort —
    /// returns an empty list if the model can't be obtained.</summary>
    public static async Task<IReadOnlyList<(double StartSec, double EndSec)>>
        DetectSpeechAsync(float[] samples, int channels, int sampleRate,
            IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var mono = PcmResampler.ToMono(samples, channels);
        var pcm16k = PcmResampler.Resample(mono, sampleRate, VadSampleRate);
        var path = await EnsureModelAsync(progress, ct).ConfigureAwait(false);

        var result = await Task.Run(() =>
        {
            using var factory = WhisperVadFactory.FromPath(path);
            using var processor = factory.CreateBuilder()
                .WithThreshold(0.5f)
                .WithMinSpeechDuration(TimeSpan.FromMilliseconds(250))
                .WithMinSilenceDuration(TimeSpan.FromMilliseconds(300))
                .WithSpeechPadding(TimeSpan.FromMilliseconds(200))
                .Build();
            var segs = processor.DetectSpeech(pcm16k);
            return segs.Select(s =>
                (s.Start.TotalSeconds, s.End.TotalSeconds)).ToList();
        }, ct).ConfigureAwait(false);
        return result;
    }
}

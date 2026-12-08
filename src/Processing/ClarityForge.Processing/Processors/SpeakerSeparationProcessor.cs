using System;
using System.Collections.Generic;
using System.Threading;
using ClarityForge.Processing.Neural;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Neural 2-speaker separation (MossFormer2, ClearerVoice-Studio)
/// — the Phase C upgrade over <see cref="VoiceIsolationProcessor"/>:
/// instead of suppressing non-speech, it splits an overlapping mixture
/// into two speaker stems.
///
/// Input is downmixed to mono, resampled to 16 kHz, separated, then
/// mapped back:
///   stereo+  → ch0 = speaker A, ch1 = speaker B, remaining channels
///              duplicate speaker A (documented layout)
///   mono     → the stem selected by <see cref="SpeakerIndex"/>
///
/// Model downloads on demand (~20 MB) to the shared models dir —
/// CF_SPKSEP_MODEL env override supported. Real-time-ish on CPU;
/// chunked internally so long exhibits don't blow memory.
/// Honest caveat: trained on clean read speech (Libri2Mix) — noisy,
/// reverberant, or >2-talker forensic audio will degrade gracefully
/// but not miraculously.
/// </summary>
public sealed class SpeakerSeparationProcessor : IAudioProcessor
{
    /// <summary>Which stem to keep for mono input: 0 = first, 1 = second.</summary>
    public int SpeakerIndex { get; set; }

    /// <summary>Chunk length fed to the model, in seconds @16 kHz.</summary>
    public double ChunkSeconds { get; set; } = 4.0;

    public string Id => "speakersep";
    public string Name => "Speaker separation (MossFormer2)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        var stats = new Dictionary<string, object?>
        {
            ["model"] = "mossformer2_ss_16k.onnx",
            ["speakerIndex"] = SpeakerIndex,
        };
        if (samples.Length == 0) return stats;
        int frames = samples.Length / channels;

        var mono = PcmResampler.ToMono(samples, channels);
        var pcm16k = PcmResampler.Resample(mono, sampleRate, 16000);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var sep = SpeakerSeparator.Create(
            new Progress<string>(m => { }), cancellationToken);
        stats["modelPath"] = sep.ModelPath;

        var (s0, s1) = sep.Separate(pcm16k,
            chunkSamples: (int)(ChunkSeconds * 16000),
            overlapSamples: 4000);
        sw.Stop();

        // resample stems back to source rate
        var a = PcmResampler.Resample(s0, 16000, sampleRate);
        var b = PcmResampler.Resample(s1, 16000, sampleRate);
        stats["stemA_frames"] = a.Length;
        stats["stemB_frames"] = b.Length;

        if (channels >= 2)
        {
            // ch0=A, ch1=B, remaining channels duplicate A
            for (int i = 0; i < frames; i++)
            {
                int o = i * channels;
                float va = i < a.Length ? a[i] : 0f;
                float vb = i < b.Length ? b[i] : 0f;
                samples[o] = va;
                samples[o + 1] = vb;
                for (int c = 2; c < channels; c++) samples[o + c] = va;
            }
            stats["layout"] = "ch0=speakerA ch1=speakerB rest=A";
        }
        else
        {
            var keep = SpeakerIndex == 1 ? b : a;
            for (int i = 0; i < frames; i++)
                samples[i] = i < keep.Length ? keep[i] : 0f;
            stats["layout"] = $"mono stem{(SpeakerIndex == 1 ? "B" : "A")}";
        }

        double audioSec = frames / (double)sampleRate;
        stats["realtimeFactor"] = Math.Round(sw.Elapsed.TotalSeconds / Math.Max(0.01, audioSec), 2);
        stats["elapsedMs"] = (long)sw.Elapsed.TotalMilliseconds;
        return stats;
    }
}

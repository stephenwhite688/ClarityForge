using System;
using System.Collections.Generic;
using System.Threading;
using ClarityForge.Processing.Neural;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// "Neural denoise" — DPDFNet (Ceva-IP, Apache-2.0) speech enhancement
/// through ONNX Runtime. Downloads the ~10–15 MB model on first use.
/// Runs each channel (or the mid channel in stereo centre-focus mode)
/// through the streaming 48 kHz model; output flows through the same
/// residual-bus/audit machinery as every other processor.
///
/// This is a learned model, not deterministic DSP — the forensic report
/// records the exact model file used. For reproducibility pin
/// CF_DPDFNET_MODEL or keep the cached model.
/// </summary>
public sealed class NeuralDenoiseProcessor : IAudioProcessor
{
    /// <summary>Model variant: "dpdfnet8" (default, better) or "dpdfnet2"
    /// (smaller/faster).</summary>
    public string Model { get; set; } = "dpdfnet8";

    /// <summary>Stereo only: enhance the mid (centred dialogue) channel and
    /// keep the side channel, attenuated by <see cref="SideSuppressionDb"/>.</summary>
    public bool CenterFocus { get; set; } = true;

    /// <summary>Side-channel attenuation in dB when <see cref="CenterFocus"/>.</summary>
    public double SideSuppressionDb { get; set; } = -6.0;

    /// <summary>Wet/dry mix: 1.0 = fully enhanced, 0.5 = blend with input.</summary>
    public double WetMix { get; set; } = 1.0;

    public string Id => "neuraldenoise";
    public string Name => "Neural denoise (DPDFNet)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0) return new Dictionary<string, object?>();
        var kind = Model.Equals("dpdfnet2", StringComparison.OrdinalIgnoreCase)
            ? DpdfNetEnhancer.ModelKind.DpdfNet2
            : DpdfNetEnhancer.ModelKind.DpdfNet8;
        using var enhancer = DpdfNetEnhancer.Create(kind, ct: cancellationToken);
        int frames = samples.Length / channels;
        float wet = (float)Math.Clamp(WetMix, 0.0, 1.0);
        float sideGain = (float)Math.Pow(10.0, SideSuppressionDb / 20.0);

        if (channels == 2 && CenterFocus)
        {
            var mid = new float[frames];
            var side = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                mid[i] = (samples[i * 2] + samples[i * 2 + 1]) * 0.5f;
                side[i] = (samples[i * 2] - samples[i * 2 + 1]) * 0.5f;
            }
            var midOut = EnhanceChannel(mid, sampleRate, enhancer, wet, cancellationToken);
            for (int i = 0; i < frames; i++)
            {
                float m = midOut[i], s = side[i] * sideGain;
                samples[i * 2] = m + s;
                samples[i * 2 + 1] = m - s;
            }
            return Stats(enhancer, frames, sampleRate, "mid/side");
        }

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ch = new float[frames];
            for (int i = 0; i < frames; i++) ch[i] = samples[i * channels + c];
            var outCh = EnhanceChannel(ch, sampleRate, enhancer, wet, cancellationToken);
            for (int i = 0; i < frames; i++) samples[i * channels + c] = outCh[i];
        }
        return Stats(enhancer, frames, sampleRate,
            channels == 2 ? "stereo-independent" : $"{channels}ch");
    }

    private static float[] EnhanceChannel(float[] mono, int sampleRate,
        DpdfNetEnhancer enhancer, float wet, CancellationToken ct)
    {
        enhancer.Reset();   // fresh GRU state per channel
        var pcm48 = PcmResampler.Resample(mono, sampleRate, DpdfNetEnhancer.SampleRate);
        var enhanced = enhancer.Enhance(pcm48, ct);
        var back = PcmResampler.Resample(enhanced, DpdfNetEnhancer.SampleRate, sampleRate);
        // wet/dry blend at original rate
        int n = Math.Min(mono.Length, back.Length);
        var result = new float[mono.Length];
        for (int i = 0; i < n; i++)
            result[i] = mono[i] * (1f - wet) + back[i] * wet;
        for (int i = n; i < mono.Length; i++) result[i] = mono[i];
        return result;
    }

    private Dictionary<string, object?> Stats(DpdfNetEnhancer e, int frames,
        int sampleRate, string mode) => new()
        {
            ["model"] = System.IO.Path.GetFileName(e.ModelPath),
            ["modelKind"] = Model,
            ["mode"] = mode,
            ["wetMix"] = WetMix,
            ["durationSec"] = Math.Round(frames / (double)sampleRate, 2),
        };
}

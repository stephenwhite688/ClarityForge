using System;
using System.Collections.Generic;
using AudioForge.Core;

namespace ClarityForge.Processing;

/// <summary>
/// Realtime stereo-field node for the monitor path: mid/side width plus
/// balance, applied in place to the first two channels. Backs the
/// spatializer XY pad — X = balance, Y = width. Passthrough at
/// balance 0 / width 1. Display/monitor grade, not a measured tool.
/// </summary>
public sealed class StereoFieldNode : AudioNode
{
    private volatile float _balance;   // -1 (full L) .. +1 (full R)
    private volatile float _width = 1f; // 0 (mono) .. 2 (extra wide)

    public float Balance { get => _balance; set => _balance = Math.Clamp(value, -1f, 1f); }
    public float Width { get => _width; set => _width = Math.Clamp(value, 0f, 2f); }

    public StereoFieldNode(int sampleRate = 48000, int channels = 2)
        : base(sampleRate, channels, "StereoField") { }

    public override IReadOnlyList<AudioParameterInfo> GetParameterInfo() => new[]
    {
        new AudioParameterInfo("field.balance", -1f, 1f, 0f, ""),
        new AudioParameterInfo("field.width", 0f, 2f, 1f, "x"),
    };

    public override bool TryGetParameter(string name, out float value)
    {
        switch (name)
        {
            case "field.balance": value = _balance; return true;
            case "field.width": value = _width; return true;
            default: value = 0; return false;
        }
    }

    public override bool TrySetParameter(string name, float value)
    {
        switch (name)
        {
            case "field.balance": Balance = value; return true;
            case "field.width": Width = value; return true;
            default: return false;
        }
    }

    public override void Process(Span<float> buffer)
    {
        int ch = Format.Channels;
        if (ch < 2) return;
        float b = _balance, w = _width;
        // fast path: neutral settings
        if (Math.Abs(b) < 1e-4f && Math.Abs(w - 1f) < 1e-4f) return;

        // linear balance gains then M/S width on the first pair
        float gl = b <= 0 ? 1f : 1f - b;
        float gr = b >= 0 ? 1f : 1f + b;
        for (int i = 0; i + 1 < buffer.Length; i += ch)
        {
            float l = buffer[i] * gl;
            float r = buffer[i + 1] * gr;
            float mid = 0.5f * (l + r);
            float side = 0.5f * (l - r) * w;
            buffer[i] = mid + side;
            buffer[i + 1] = mid - side;
        }
    }
}

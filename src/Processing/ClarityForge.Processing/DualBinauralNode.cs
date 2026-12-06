using System;
using System.Collections.Generic;
using AudioForge.Core;
using AudioForge.DSP.Spatial;

namespace ClarityForge.Processing;

/// <summary>
/// Dual-source binaural monitor node: treats the left channel as source A
/// and the right channel as source B, spatialises each through its own
/// <see cref="BinauralPannerNode"/> (ITD/ILD/distance), and sums the two
/// binaural outputs. For stereo recordings with already-separated voices
/// this approximates the spec's "Speaker A at 30° left, Speaker B at
/// 30° right" cockpit-party monitor. Mono input is dual-monoed into both
/// sources (phasey — use for effect, not analysis).
/// Monitor grade only — not a measured tool.
/// </summary>
public sealed class DualBinauralNode : AudioNode
{
    private readonly BinauralPannerNode _a;
    private readonly BinauralPannerNode _b;
    private float[] _tmpA = Array.Empty<float>();
    private float[] _tmpB = Array.Empty<float>();
    private bool _aOn = true, _bOn = true;

    public DualBinauralNode(int sampleRate = 48000, int channels = 2)
        : base(sampleRate, channels, "DualBinaural")
    {
        _a = new BinauralPannerNode(sampleRate, 2, "SrcA");
        _b = new BinauralPannerNode(sampleRate, 2, "SrcB");
    }

    public bool SourceAEnabled { get => _aOn; set { _aOn = value; _a.Enabled = value; } }
    public bool SourceBEnabled { get => _bOn; set { _bOn = value; _b.Enabled = value; } }

    public void SetSourceA(float az, float el, float dist)
    {
        _a.AzimuthDeg = az; _a.ElevationDeg = el; _a.DistanceM = dist;
    }
    public void SetSourceB(float az, float el, float dist)
    {
        _b.AzimuthDeg = az; _b.ElevationDeg = el; _b.DistanceM = dist;
    }
    public (float Az, float El, float Dist) GetSourceA() => (_a.AzimuthDeg, _a.ElevationDeg, _a.DistanceM);
    public (float Az, float El, float Dist) GetSourceB() => (_b.AzimuthDeg, _b.ElevationDeg, _b.DistanceM);

    public override IReadOnlyList<AudioParameterInfo> GetParameterInfo() => new[]
    {
        new AudioParameterInfo("spatial.a.azimuth", -180f, 180f, _a.AzimuthDeg, "deg"),
        new AudioParameterInfo("spatial.a.elevation", -90f, 90f, _a.ElevationDeg, "deg"),
        new AudioParameterInfo("spatial.a.distance", 0.1f, 100f, _a.DistanceM, "m"),
        new AudioParameterInfo("spatial.b.azimuth", -180f, 180f, _b.AzimuthDeg, "deg"),
        new AudioParameterInfo("spatial.b.elevation", -90f, 90f, _b.ElevationDeg, "deg"),
        new AudioParameterInfo("spatial.b.distance", 0.1f, 100f, _b.DistanceM, "m"),
    };

    public override bool TryGetParameter(string name, out float value)
    {
        value = name switch
        {
            "spatial.a.azimuth" => _a.AzimuthDeg,
            "spatial.a.elevation" => _a.ElevationDeg,
            "spatial.a.distance" => _a.DistanceM,
            "spatial.b.azimuth" => _b.AzimuthDeg,
            "spatial.b.elevation" => _b.ElevationDeg,
            "spatial.b.distance" => _b.DistanceM,
            _ => float.NaN,
        };
        return !float.IsNaN(value);
    }

    public override bool TrySetParameter(string name, float value)
    {
        switch (name)
        {
            case "spatial.a.azimuth": _a.AzimuthDeg = value; return true;
            case "spatial.a.elevation": _a.ElevationDeg = value; return true;
            case "spatial.a.distance": _a.DistanceM = value; return true;
            case "spatial.b.azimuth": _b.AzimuthDeg = value; return true;
            case "spatial.b.elevation": _b.ElevationDeg = value; return true;
            case "spatial.b.distance": _b.DistanceM = value; return true;
            default: return false;
        }
    }

    public override void Reset()
    {
        _a.Reset(); _b.Reset();
    }

    public override void Process(Span<float> buffer)
    {
        if (Format is null) return;
        int ch = Math.Max(1, Format.Channels);
        int frames = buffer.Length / ch;
        if (frames <= 0) return;
        if (!_aOn && !_bOn) return;

        // ensure child panners share our format
        if (_a.Format is null || _a.Format.SampleRate != Format.SampleRate)
        {
            _a.Prepare(Format); _b.Prepare(Format);
        }

        int need = frames * 2;
        if (_tmpA.Length < need) { _tmpA = new float[need]; _tmpB = new float[need]; }

        bool stereo = ch >= 2;
        for (int i = 0; i < frames; i++)
        {
            float l = buffer[i * ch];
            float r = stereo ? buffer[i * ch + 1] : l;
            // duplicate each source into both panner inputs — the panner
            // mono-sums its input, so L-only/R-only must be dual-monoed
            _tmpA[i * 2] = l; _tmpA[i * 2 + 1] = l;
            _tmpB[i * 2] = r; _tmpB[i * 2 + 1] = r;
        }

        var spanA = _tmpA.AsSpan(0, need);
        var spanB = _tmpB.AsSpan(0, need);
        if (_aOn) _a.Process(spanA); else spanA.Clear();
        if (_bOn) _b.Process(spanB); else spanB.Clear();

        for (int i = 0; i < frames; i++)
        {
            if (stereo)
            {
                // sum the two binaural stereo images: each ear gets both
                // sources at their own az/el/distance positions
                buffer[i * ch] = spanA[i * 2] + spanB[i * 2];
                buffer[i * ch + 1] = spanA[i * 2 + 1] + spanB[i * 2 + 1];
            }
            else
            {
                buffer[i] = (spanA[i * 2] + spanA[i * 2 + 1]
                           + spanB[i * 2] + spanB[i * 2 + 1]) * 0.25f;
            }
        }
    }
}

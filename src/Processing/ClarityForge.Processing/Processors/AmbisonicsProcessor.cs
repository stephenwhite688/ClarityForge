using System;
using System.Collections.Generic;
using System.Threading;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// First-order Ambisonics (FOA) decoder — deterministic DSP, no ML.
///
/// Input must be 4 channels. Two channel orders are supported:
///   "ambix"   — W,X,Y,Z (X=front, Y=left, Z=up) — the AmbiX standard
///   "bformat" — W,Y,Z,X — classic B-format recording order
///
/// Modes:
///   "stereo" — decode to a stereo image with listener yaw rotation.
///              Output layout: ch0=L, ch1=R, ch2=W (omni bed), ch3=Z
///              (height preserved raw for downstream use).
///   "omni"   — extract the W channel (omnidirectional bed) to all
///              four channels — plays as mono, isolates the unpanned mix.
///   "beam"   — first-order cardioid beamform toward AzimuthDeg /
///              ElevationDeg, duplicated to all channels (mono content).
///
/// Normalization: SN3D/AmbiX is the default assumption (DipoleGain=1).
/// N3D-encoded material has √3-larger first-order components — set
/// DipoleGain=0.577 for correct panning/beam weights.
/// </summary>
public sealed class AmbisonicsProcessor : IAudioProcessor
{
    /// <summary>"stereo" | "omni" | "beam".</summary>
    public string Mode { get; set; } = "stereo";

    /// <summary>Listener yaw in degrees for stereo decode — rotates the
    /// soundfield around the listener (0 = facing front/+X).</summary>
    public double YawDeg { get; set; }

    /// <summary>Front-back contribution to stereo level (equal L+R).
    /// Higher = front sounds louder than rear. Default 0.3.</summary>
    public double FrontGain { get; set; } = 0.3;

    /// <summary>Lateral pan-law gain. 0.577 (=1/√3) gives a hard-left
    /// source near-zero on the right for SN3D material.</summary>
    public double SideGain { get; set; } = 0.577;

    /// <summary>Height folded equally into L+R (0 = ignore Z).</summary>
    public double HeightMix { get; set; }

    /// <summary>Scale on all first-order (X/Y/Z) contributions.
    /// 1.0 for SN3D/AmbiX, 0.577 for N3D.</summary>
    public double DipoleGain { get; set; } = 1.0;

    /// <summary>"ambix" (W,X,Y,Z) or "bformat" (W,Y,Z,X).</summary>
    public string ChannelOrder { get; set; } = "ambix";

    /// <summary>Beam mode: target azimuth, degrees. 0=front, +90=left.</summary>
    public double AzimuthDeg { get; set; }

    /// <summary>Beam mode: target elevation, degrees (+up).</summary>
    public double ElevationDeg { get; set; }

    /// <summary>Beam mode: W (omni) weight — higher widens the lobe.</summary>
    public double BeamOmniGain { get; set; } = 1.0;

    /// <summary>Beam mode: dipole weight toward the target direction.</summary>
    public double BeamDipoleGain { get; set; } = 1.0;

    public string Id => "ambisonics";
    public string Name => "Ambisonics decoder (FOA)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        var stats = new Dictionary<string, object?>
        {
            ["mode"] = Mode,
            ["channelOrder"] = ChannelOrder,
        };
        if (channels != 4 || samples.Length == 0)
        {
            stats["skipped"] = channels != 4 ? "needs 4 channels" : "empty";
            return stats;
        }

        // channel index map: W, X(front), Y(left), Z(up)
        int w = 0, x = 1, y = 2, z = 3;
        if (string.Equals(ChannelOrder, "bformat", StringComparison.OrdinalIgnoreCase))
        { x = 3; y = 1; z = 2; }

        int frames = samples.Length / 4;
        string mode = Mode.ToLowerInvariant();

        if (mode == "omni")
        {
            for (int i = 0; i < frames; i++)
            {
                float wv = samples[i * 4 + w];
                for (int c = 0; c < 4; c++) samples[i * 4 + c] = wv;
            }
            stats["layout"] = "omni->all channels";
            return stats;
        }

        double dg = DipoleGain;
        if (mode == "beam")
        {
            double az = AzimuthDeg * Math.PI / 180.0;
            double el = ElevationDeg * Math.PI / 180.0;
            // unit vector: x=front, y=left, z=up
            float ux = (float)(Math.Cos(el) * Math.Cos(az));
            float uy = (float)(Math.Cos(el) * Math.Sin(az));
            float uz = (float)Math.Sin(el);
            float bo = (float)BeamOmniGain, bd = (float)(BeamDipoleGain * dg);
            for (int i = 0; i < frames; i++)
            {
                int o = i * 4;
                float v = bo * samples[o + w]
                    + bd * (ux * samples[o + x] + uy * samples[o + y]
                            + uz * samples[o + z]);
                for (int c = 0; c < 4; c++) samples[o + c] = v;
            }
            stats["layout"] = "beam->all channels";
            stats["azimuthDeg"] = AzimuthDeg;
            stats["elevationDeg"] = ElevationDeg;
            return stats;
        }

        // stereo decode
        double yaw = YawDeg * Math.PI / 180.0;
        float cy = (float)Math.Cos(yaw), sy = (float)Math.Sin(yaw);
        float fg = (float)(FrontGain * dg), sg = (float)(SideGain * dg);
        float hm = (float)(HeightMix * dg);
        for (int i = 0; i < frames; i++)
        {
            int o = i * 4;
            float wv = samples[o + w];
            // rotate listener frame: forward = X·cosψ + Y·sinψ,
            // lateral = −X·sinψ + Y·cosψ
            float fwd = cy * samples[o + x] + sy * samples[o + y];
            float lat = -sy * samples[o + x] + cy * samples[o + y];
            float h = hm * samples[o + z];
            float l = wv + fg * fwd + sg * lat + h;
            float r = wv + fg * fwd - sg * lat + h;
            samples[o] = l;
            samples[o + 1] = r;
            samples[o + 2] = wv;              // omni bed preserved
            samples[o + 3] = samples[o + z];  // height preserved raw
        }
        stats["layout"] = "ch0=L ch1=R ch2=W ch3=Z";
        stats["yawDeg"] = YawDeg;
        return stats;
    }
}

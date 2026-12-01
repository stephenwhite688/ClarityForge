using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.Analysis;
using AudioForge.DSP;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Detects mains-frequency hum (50/60 Hz and harmonics) and removes it
/// with narrow notch filters at each detected harmonic. Detection uses
/// the engine's HumDetector; only applied when confidence exceeds the
/// configured threshold.
/// </summary>
public sealed class DehumProcessor : IAudioProcessor
{
    /// <summary>Minimum detector confidence required to apply processing.</summary>
    public double MinConfidence { get; set; } = 0.4;

    /// <summary>Q factor for each notch — higher is narrower/less audible.</summary>
    public double NotchQ { get; set; } = 30.0;

    /// <summary>Only notches harmonics at or above this level (dBFS).</summary>
    public double MinToneDb { get; set; } = -55.0;

    /// <summary>Override detection: process this fundamental (Hz) and its
    /// harmonics even when the detector finds nothing.</summary>
    public double? FundamentalOverrideHz { get; set; }

    public string Id => "dehum";
    public string Name => "De-hum";

    /// <summary>
    /// Grid mains hum sits within a fraction of a Hz of exactly 50 or 60.
    /// FFT bin resolution leaves up to ~±0.7 Hz error at 32k — snap to the
    /// nominal frequency when close so the notch lands dead centre.
    /// </summary>
    private static double SnapToMains(double hz)
    {
        if (Math.Abs(hz - 50.0) < 1.5) return 50.0;
        if (Math.Abs(hz - 60.0) < 1.5) return 60.0;
        return hz;
    }

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        HumDetector.Report report;
        double fundamental;
        var tones = new List<HumDetector.Tone>();

        if (FundamentalOverrideHz is { } forced)
        {
            report = new HumDetector.Report();
            fundamental = forced;
        }
        else
        {
            // 32k FFT gives ~1.3 Hz resolution at 44.1 kHz — fine enough to
            // place a notch on the actual hum fundamental (8192 only gives
            // ~5 Hz, which misses 50 Hz by several Hz).
            report = HumDetector.Analyze(samples, channels, sampleRate, fftSize: 32768);
            if (report.Confidence < MinConfidence || report.FundamentalHz <= 0)
            {
                return new Dictionary<string, object?>
                {
                    ["applied"] = false,
                    ["reason"] = "no hum detected",
                    ["detectedFundamentalHz"] = report.FundamentalHz,
                    ["detectedConfidence"] = report.Confidence,
                    ["harmonicsDetected"] = report.HarmonicCount,
                };
            }
            fundamental = SnapToMains(report.FundamentalHz);
            tones.AddRange(report.Tones);
        }

        // Build notch filters: one chain per channel, one biquad per harmonic.
        int maxHarmonic = FundamentalOverrideHz is not null
            ? 10
            : Math.Min(10, tones.Count > 0 ? tones.Max(t => t.Harmonic) : 0);

        var chains = new BiquadFilter[channels][];
        int filterCount = 0;
        for (int c = 0; c < channels; c++)
        {
            var list = new List<BiquadFilter>();
            for (int h = 1; h <= maxHarmonic; h++)
            {
                double hz = fundamental * h;
                if (hz >= sampleRate / 2.0 * 0.95) break;
                if (FundamentalOverrideHz is null)
                {
                    var tone = tones.Find(t => t.Harmonic == h);
                    if (tone is null || tone.AmplitudeDb < MinToneDb) continue;
                }
                var f = new BiquadFilter(sampleRate, BiquadType.Notch);
                f.SetParams((float)hz, (float)NotchQ);
                list.Add(f);
            }
            chains[c] = list.ToArray();
            filterCount = Math.Max(filterCount, list.Count);
        }

        if (filterCount == 0)
        {
            return new Dictionary<string, object?>
            {
                ["applied"] = false,
                ["reason"] = "no harmonics above threshold",
                ["detectedFundamentalHz"] = fundamental,
                ["detectedConfidence"] = report.Confidence,
            };
        }

        int frames = samples.Length / channels;
        for (int i = 0; i < frames; i++)
        {
            if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            int offset = i * channels;
            for (int c = 0; c < channels; c++)
            {
                float y = samples[offset + c];
                foreach (var f in chains[c]) y = f.ProcessSample(y);
                samples[offset + c] = y;
            }
        }

        return new Dictionary<string, object?>
        {
            ["applied"] = true,
            ["fundamentalHz"] = fundamental,
            ["notchQ"] = NotchQ,
            ["minToneDb"] = MinToneDb,
            ["harmonicsNotched"] = filterCount,
            ["detectedConfidence"] = report.Confidence,
            ["detectedPeakToneDb"] = report.PeakAmplitudeDb,
        };
    }
}

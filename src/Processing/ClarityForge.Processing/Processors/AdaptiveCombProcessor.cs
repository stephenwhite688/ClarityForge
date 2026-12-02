using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AudioForge.Analysis;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Adaptive comb / harmonic hum removal for non-stationary interference —
/// revving engines, generators, drones, and fluctuating mains hum that a
/// static notch filter cannot track. The pitch tracker extracts a
/// fundamental-frequency contour; a spectral modifier then attenuates every
/// STFT bin lying within a narrow band of each harmonic k·f₀(t).
/// </summary>
/// <remarks>
/// Deterministic DSP only. Frames where the tracker confidence is low are
/// left untouched, protecting programme material between interference
/// episodes.
/// </remarks>
public sealed class AdaptiveCombProcessor : IAudioProcessor
{
    /// <summary>Pitch search range (Hz) — covers hum fundamentals and low engine notes.</summary>
    public double MinFreqHz { get; set; } = 50.0;
    public double MaxFreqHz { get; set; } = 500.0;

    /// <summary>Highest harmonic suppressed (k·f₀).</summary>
    public int MaxHarmonics { get; set; } = 20;

    /// <summary>Half-width of each harmonic notch as a fraction of the
    /// harmonic frequency. Needs to be wide enough to cover STFT bin
    /// spacing + window leakage: ~3-6 % works well at fftSize 8192.</summary>
    public double NotchWidthPct { get; set; } = 0.05;

    /// <summary>Residual gain inside a notch (0 = full suppression).</summary>
    public double NotchDepth { get; set; } = 0.15;

    /// <summary>Minimum pitch-tracker confidence required to suppress a frame.</summary>
    public double MinConfidence { get; set; } = 0.5;

    /// <summary>STFT size for the suppression pass. 8192 gives ~6 Hz bins —
    /// needed to resolve low-order hum harmonics; costs ~4× vs 2048.</summary>
    public int FftSize { get; set; } = 8192;

    public string Id => "adaptivecomb";
    public string Name => "Adaptive comb (hum/engine)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0) return new Dictionary<string, object?>();

        // Pitch contour on a mono downmix (interference is typically common-mode).
        // Frame length must contain several f₀ periods for reliable
        // autocorrelation — scale it with the lowest frequency of interest
        // (46 ms is marginal below ~80 Hz; 92 ms covers 50 Hz hum).
        double frameMs = Math.Max(46.0, Math.Min(200.0, 4000.0 / MinFreqHz));
        var pitch = PitchTracker.Analyze(samples, channels, sampleRate,
            frameMs: frameMs, hopMs: frameMs / 2, minFreq: MinFreqHz, maxFreq: MaxFreqHz);

        var voiced = pitch.Frames.Where(f => f.Confidence >= MinConfidence && f.FrequencyHz > 0)
            .OrderBy(f => f.TimeSeconds).ToArray();
        if (voiced.Length < 3)
            return new Dictionary<string, object?> { ["skipped"] = "no stable pitch track" };

        var modifier = new CombSuppressModifier(voiced, sampleRate, FftSize,
            MaxHarmonics, NotchWidthPct, NotchDepth);

        var input = samples.ToArray();
        Stft.ProcessInterleaved(input, samples, channels, modifier, sampleRate,
            FftSize, FftSize / 4, WindowType.Hann);

        return new Dictionary<string, object?>
        {
            ["pitchFrames"] = pitch.Frames.Length,
            ["voicedFrames"] = voiced.Length,
            ["medianF0Hz"] = pitch.MedianFrequencyHz,
            ["f0RangeHz"] = $"{pitch.MinFrequencyHz:F0}..{pitch.MaxFrequencyHz:F0}",
            ["maxHarmonics"] = MaxHarmonics,
            ["notchWidthPct"] = NotchWidthPct,
            ["notchDepth"] = NotchDepth,
            ["binsSuppressed"] = modifier.BinsSuppressed,
        };
    }

    /// <summary>Spectral modifier that notches bins near k·f₀(t).</summary>
    private sealed class CombSuppressModifier : ISpectralModifier
    {
        private readonly PitchTracker.FrameResult[] _pitch;
        private readonly int _sampleRate;
        private readonly int _fftSize;
        private readonly int _maxHarmonics;
        private readonly double _widthPct;
        private readonly double _depth;
        private readonly double _binHz;
        private readonly double _hopSec;

        public long BinsSuppressed;

        public CombSuppressModifier(PitchTracker.FrameResult[] pitch, int sampleRate,
            int fftSize, int maxHarmonics, double widthPct, double depth)
        {
            _pitch = pitch;
            _sampleRate = sampleRate;
            _fftSize = fftSize;
            _maxHarmonics = maxHarmonics;
            _widthPct = widthPct;
            _depth = depth;
            _binHz = (double)sampleRate / fftSize;
            _hopSec = pitch.Length > 1
                ? pitch[1].TimeSeconds - pitch[0].TimeSeconds
                : 0.023;
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            // Nearest pitch frame by time (pitch frames are ~46 ms apart,
            // STFT frames ~43 ms at hop N/4 — close enough for notch tracking).
            int idx = (int)Math.Round((timeSeconds - _pitch[0].TimeSeconds) / _hopSec);
            idx = Math.Clamp(idx, 0, _pitch.Length - 1);
            double f0 = _pitch[idx].FrequencyHz;
            if (f0 <= 0) return;

            // Apply identical gain to mirrored bins so Hermitian symmetry
            // (and therefore a real-valued IFFT) is preserved exactly.
            int half = _fftSize / 2;
            int maxK = Math.Min(_maxHarmonics, (int)((half + 1) * _binHz / f0));
            for (int b = 1; b < _fftSize; b++)
            {
                int mb = b <= half ? b : _fftSize - b;
                if (mb == 0) continue;
                double freq = mb * _binHz;
                int k = (int)Math.Round(freq / f0);
                if (k < 1 || k > maxK) continue;
                double harmonic = k * f0;
                double halfWidth = harmonic * _widthPct;
                if (Math.Abs(freq - harmonic) > halfWidth) continue;

                double edgeDist = Math.Abs(freq - harmonic) / halfWidth; // 0..1
                double gain = _depth + (1.0 - _depth) * edgeDist;
                re[b] *= (float)gain;
                im[b] *= (float)gain;
                BinsSuppressed++;
            }
        }
    }
}

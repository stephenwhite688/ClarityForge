using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Broadband noise reduction via spectral subtraction in the STFT domain.
/// A first pass identifies the quietest frames (likely noise-only), builds a
/// per-bin noise magnitude profile, then a second pass attenuates each bin
/// proportionally to the estimated noise floor with a spectral floor to
/// prevent musical-noise dropouts.
/// </summary>
/// <remarks>
/// This is the deterministic Phase-2 baseline — no neural network, fully
/// reproducible, and its residual (input − output) is exactly what was
/// removed, satisfying forensic audit requirements. A learned masker can be
/// layered on later via the same <see cref="ISpectralModifier"/> hook.
/// </remarks>
public sealed class DehissProcessor : IAudioProcessor
{
    /// <summary>STFT size; also sets frequency resolution (~23 Hz at 2048/48k).</summary>
    public int FftSize { get; set; } = 2048;

    /// <summary>Fraction of frames (quietest by energy) used for the noise profile.</summary>
    public double NoiseFrameFraction { get; set; } = 0.10;

    /// <summary>Over-subtraction factor: 1.0 = exact estimate, 2.0+ = aggressive.</summary>
    public double OverSubtraction { get; set; } = 2.0;

    /// <summary>Minimum gain floor per bin (linear). 0.02 ≈ −34 dB residual.</summary>
    public double SpectralFloor { get; set; } = 0.02;

    /// <summary>
    /// Compensation for minimum-statistics bias: the per-bin temporal minimum
    /// magnitude underestimates the mean noise floor, so the profile is scaled
    /// up by this factor. ~2.5 is typical for a few hundred frames.
    /// </summary>
    public double NoiseMinCompensation { get; set; } = 2.5;

    public string Id => "dehiss";
    public string Name => "De-hiss (spectral subtraction)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0) return new Dictionary<string, object?>();
        int hop = FftSize / 4;
        long frames = samples.Length / channels;
        int nFrames = (int)((frames + hop - 1) / hop);
        if (nFrames < 4) return new Dictionary<string, object?> { ["skipped"] = "too short" };

        // ---- Pass 1+2 per channel: profile noise, then subtract ----
        var mono = new float[frames];
        var proc = new float[frames];
        var profiles = new float[channels][];
        int bins = FftSize / 2 + 1;
        double totalGainDb = 0;
        long gainSamples = 0;

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Deinterleave.
            for (long i = 0; i < frames; i++) mono[i] = samples[(int)(i * channels + c)];

            // Pass 1: harvest per-bin minimum noise magnitude (minimum
            // statistics — robust to intermittent programme content).
            var collector = new NoiseProfileCollector(bins);
            Stft.ProcessChannel(mono, proc, collector, sampleRate, FftSize, hop, WindowType.Hann);
            collector.Finalize(NoiseMinCompensation);
            profiles[c] = collector.Profile;

            // Pass 2: spectral subtraction.
            var subtractor = new SpectralSubtractionModifier(profiles[c], OverSubtraction, SpectralFloor);
            Stft.ProcessChannel(mono, proc, subtractor, sampleRate, FftSize, hop, WindowType.Hann);
            totalGainDb += subtractor.MeanGainDb * bins * nFrames;
            gainSamples += (long)bins * nFrames;

            // Write back interleaved.
            for (long i = 0; i < frames; i++) samples[(int)(i * channels + c)] = proc[i];
        }

        return new Dictionary<string, object?>
        {
            ["fftSize"] = FftSize,
            ["hop"] = hop,
            ["framesAnalyzed"] = nFrames,
            ["noiseMinCompensation"] = NoiseMinCompensation,
            ["overSubtraction"] = OverSubtraction,
            ["spectralFloor"] = SpectralFloor,
            ["meanGainDb"] = gainSamples > 0 ? totalGainDb / gainSamples : 0.0,
        };
    }

    /// <summary>Tracks the per-bin temporal minimum magnitude (minimum statistics).</summary>
    private sealed class NoiseProfileCollector : ISpectralModifier
    {
        private readonly int _bins;
        private readonly double[] _min;

        public float[] Profile { get; }

        public NoiseProfileCollector(int bins)
        {
            _bins = bins;
            _min = new double[bins];
            for (int b = 0; b < bins; b++) _min[b] = double.MaxValue;
            Profile = new float[bins];
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            for (int b = 0; b < _bins; b++)
            {
                double mag = Math.Sqrt(re[b] * re[b] + im[b] * im[b]);
                if (mag < _min[b]) _min[b] = mag;
            }
        }

        /// <summary>Call after processing to finalise the profile.</summary>
        public void Finalize(double minCompensation)
        {
            for (int b = 0; b < _bins; b++)
                Profile[b] = _min[b] == double.MaxValue ? 0f : (float)(_min[b] * minCompensation);
        }
    }

    /// <summary>Applies magnitude-domain spectral subtraction with a gain floor.</summary>
    private sealed class SpectralSubtractionModifier : ISpectralModifier
    {
        private readonly float[] _noise;
        private readonly double _alpha;
        private readonly double _floor;

        public double MeanGainDb { get; private set; }
        private double _gainSum;
        private long _gainCount;

        public SpectralSubtractionModifier(float[] noise, double alpha, double floor)
        {
            _noise = noise;
            _alpha = alpha;
            _floor = floor;
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            // Noise profile covers bins 0..N/2. The spectrum is Hermitian for
            // real input, so bin N-b mirrors bin b — apply the same gain to
            // both to preserve conjugate symmetry (required for a real IFFT).
            int n = re.Length;
            int half = _noise.Length;
            for (int b = 0; b < n; b++)
            {
                int nb = b < half ? b : n - b;
                if (nb >= half) continue; // b == n/2 handled above via nb == half-? guard
                double mag = Math.Sqrt(re[b] * re[b] + im[b] * im[b]);
                if (mag < 1e-12) continue;
                double gain = 1.0 - _alpha * _noise[nb] / mag;
                if (gain < _floor) gain = _floor;
                if (gain > 1.0) gain = 1.0;
                re[b] = (float)(re[b] * gain);
                im[b] = (float)(im[b] * gain);
                _gainSum += 20.0 * Math.Log10(Math.Max(gain, 1e-6));
                _gainCount++;
            }
            MeanGainDb = _gainCount > 0 ? _gainSum / _gainCount : 0;
        }
    }
}

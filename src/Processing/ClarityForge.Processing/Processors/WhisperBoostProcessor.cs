using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// "Whisper boost" — upward expansion that makes faint background voices and
/// low-level programme material audible without pumping the loud parts.
/// Implemented as a per-bin spectral expander on the STFT engine: each bin's
/// smoothed magnitude envelope drives a gain that boosts content below a
/// threshold and leaves loud content untouched, with temporal gain smoothing
/// to avoid musical-noise artifacts.
/// </summary>
/// <remarks>
/// Deterministic DSP — the residual (input − output) is exactly what was
/// boosted, preserving forensic auditability. Complements loudness
/// normalisation, which should run afterwards.
/// </remarks>
public sealed class WhisperBoostProcessor : IAudioProcessor
{
    /// <summary>STFT size.</summary>
    public int FftSize { get; set; } = 2048;

    /// <summary>Envelope level below which expansion applies, in dBFS
    /// (e.g. -45 = material quieter than −45 dBFS gets boosted).</summary>
    public double ThresholdDb { get; set; } = -45.0;

    /// <summary>Maximum boost applied to the quietest material, in dB
    /// (e.g. 18 = up to +18 dB).</summary>
    public double MaxBoostDb { get; set; } = 18.0;

    /// <summary>Expansion slope: 1.0 = full expansion to threshold,
    /// 0.5 = gentler. Maps quiet level to boost amount.</summary>
    public double Expansion { get; set; } = 1.0;

    /// <summary>Envelope follower attack coefficient (per frame, 0..1).</summary>
    public double Attack { get; set; } = 0.5;

    /// <summary>Envelope follower release coefficient (per frame, 0..1).</summary>
    public double Release { get; set; } = 0.05;

    /// <summary>Gain smoothing coefficient (per frame) — prevents bin-to-bin
    /// gain flutter. Lower = smoother but slower.</summary>
    public double GainSmoothing { get; set; } = 0.7;

    public string Id => "whisperboost";
    public string Name => "Whisper boost (spectral expander)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0) return new Dictionary<string, object?>();

        var modifier = new SpectralExpander(channels, FftSize,
            ThresholdDb, MaxBoostDb, Expansion, Attack, Release, GainSmoothing);

        var input = samples.ToArray();
        Stft.ProcessInterleaved(input, samples, channels, modifier, sampleRate,
            FftSize, FftSize / 4, WindowType.Hann);

        return new Dictionary<string, object?>
        {
            ["fftSize"] = FftSize,
            ["thresholdDb"] = ThresholdDb,
            ["maxBoostDb"] = MaxBoostDb,
            ["expansion"] = Expansion,
            ["meanGainDb"] = modifier.MeanGainDb,
        };
    }

    /// <summary>Per-bin envelope follower + upward expander gain computer.</summary>
    private sealed class SpectralExpander : ISpectralModifier
    {
        private readonly int _channels;
        private readonly int _fftSize;
        private readonly float _thresholdLin;
        private readonly float _maxGainLin;
        private readonly double _expansion;
        private readonly float _attack, _release, _smooth;
        private readonly float _normFactor;

        private float[][]? _env;    // smoothed magnitude envelope per channel/bin
        private float[][]? _gain;   // smoothed gain per channel/bin
        private readonly double[] _gainSum = new double[1];
        private long _gainCount;

        public double MeanGainDb => _gainCount > 0 ? _gainSum[0] / _gainCount : 0;

        public SpectralExpander(int channels, int fftSize, double thresholdDb,
            double maxBoostDb, double expansion, double attack, double release, double gainSmoothing)
        {
            _channels = channels;
            _fftSize = fftSize;
            _thresholdLin = (float)Math.Pow(10.0, thresholdDb / 20.0);
            _maxGainLin = (float)Math.Pow(10.0, maxBoostDb / 20.0);
            _expansion = expansion;
            _attack = (float)attack;
            _release = (float)release;
            _smooth = (float)gainSmoothing;
            // FFT bin magnitude ≈ amplitude · fftSize/4 for a Hann-windowed
            // sine; normalise so the threshold (dBFS) compares to signal level.
            _normFactor = fftSize / 4f;
        }

        private void EnsureState(int channel)
        {
            _env ??= new float[_channels][];
            _gain ??= new float[_channels][];
            if (_env[channel] is null)
            {
                int bins = _fftSize;
                _env[channel] = new float[bins];
                _gain[channel] = new float[bins];
                // Start at unity so the first frames aren't over-boosted.
                for (int b = 0; b < bins; b++) _gain[channel][b] = 1f;
            }
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            EnsureState(channel);
            var env = _env[channel]!;
            var gain = _gain[channel]!;
            float thr = _thresholdLin;
            int bins = Math.Min(re.Length, env.Length);

            // Note: |X[N-b]| = |X[b]| for real input, so mirrored bins evolve
            // identical envelopes and gains — Hermitian symmetry is preserved.
            for (int b = 1; b < bins; b++)
            {
                float mag = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]) / _normFactor;

                // Envelope follower (asymmetric attack/release on magnitude).
                float a = mag > env[b] ? _attack : _release;
                env[b] = env[b] + a * (mag - env[b]);

                // Upward expansion: quiet → boost toward MaxBoostDb, loud → 1.
                // target = (env/thr)^(-expansion·k), clamped to [1, maxGain].
                float ratio = env[b] / MathF.Max(thr, 1e-8f);
                float target;
                if (ratio >= 1f) target = 1f;
                else
                {
                    // boost grows as level drops below threshold
                    float depth = 1f - ratio;                    // 0..1
                    float boost = MathF.Pow(depth, (float)_expansion);
                    target = 1f + (_maxGainLin - 1f) * boost;
                    if (target > _maxGainLin) target = _maxGainLin;
                }

                // Smooth gain to avoid musical noise.
                float g = gain[b] + _smooth * (target - gain[b]);
                gain[b] = g;

                // Apply smoothed gain. Mirrored bins compute identical gains
                // from identical magnitudes, preserving Hermitian symmetry.
                re[b] *= g;
                im[b] *= g;
                _gainSum[0] += 20.0 * Math.Log10(Math.Max(g, 1e-6));
                _gainCount++;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Bandwidth extension for band-limited sources (telephone intercepts,
/// narrowband radio, compressed surveillance audio). Reconstructs missing
/// spectral regions deterministically by folding existing energy:
/// <list type="bullet">
/// <item>High band: content above <see cref="HighCutoffHz"/> is synthesised
/// by mirroring the upper mid-band (fold-down by one octave) with a spectral
/// tilt — restores air and consonant definition.</item>
/// <item>Low band: missing fundamental region below
/// <see cref="LowCutoffHz"/> is synthesised by folding the low mid-band down,
/// recovering vocal fundamental and body.</item>
/// </list>
/// No neural network, fully reproducible — the folded content is derived
/// arithmetically from the recorded signal.
/// </summary>
public sealed class BandwidthExtensionProcessor : IAudioProcessor
{
    /// <summary>Below this frequency is treated as missing (telephone ≈ 300 Hz).</summary>
    public double LowCutoffHz { get; set; } = 300.0;

    /// <summary>Above this frequency is treated as missing (telephone ≈ 3.4 kHz).</summary>
    public double HighCutoffHz { get; set; } = 3400.0;

    /// <summary>Lowest frequency synthesised in the low extension.</summary>
    public double LowExtendToHz { get; set; } = 80.0;

    /// <summary>Highest frequency synthesised in the high extension.</summary>
    public double HighExtendToHz { get; set; } = 6800.0;

    /// <summary>Gain applied to folded content (0..1; 0.5 = −6 dB).</summary>
    public double FoldGain { get; set; } = 0.5;

    /// <summary>High-band spectral tilt: folded content rolls off at this
    /// rate (dB/octave, negative = darker).</summary>
    public double HighBandTiltDbPerOct { get; set; } = -6.0;

    public bool ExtendLow { get; set; } = true;
    public bool ExtendHigh { get; set; } = true;

    /// <summary>STFT size — larger gives finer low-band resolution.</summary>
    public int FftSize { get; set; } = 4096;

    public string Id => "bandwidthext";
    public string Name => "Bandwidth extension (spectral folding)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0 || (!ExtendLow && !ExtendHigh))
            return new Dictionary<string, object?>();
        if (sampleRate / 2.0 <= HighCutoffHz + 500)
            return new Dictionary<string, object?> { ["skipped"] = "sample rate too low for extension" };

        var modifier = new SpectralFolder(sampleRate, FftSize,
            LowCutoffHz, HighCutoffHz, LowExtendToHz, HighExtendToHz,
            FoldGain, HighBandTiltDbPerOct, ExtendLow, ExtendHigh);

        var input = samples.ToArray();
        Stft.ProcessInterleaved(input, samples, channels, modifier, sampleRate,
            FftSize, FftSize / 4, WindowType.Hann);

        return new Dictionary<string, object?>
        {
            ["lowBand"] = ExtendLow ? $"{LowExtendToHz:F0}-{LowCutoffHz:F0} Hz" : "off",
            ["highBand"] = ExtendHigh ? $"{HighCutoffHz:F0}-{HighExtendToHz:F0} Hz" : "off",
            ["foldGain"] = FoldGain,
            ["fftSize"] = FftSize,
        };
    }

    /// <summary>
    /// Folds donor-band energy into the missing bands. Reads only from the
    /// preserved band (never writes there), so processing order is safe.
    /// </summary>
    private sealed class SpectralFolder : ISpectralModifier
    {
        private readonly int _sampleRate;
        private readonly int _fftSize;
        private readonly double _lowCut, _highCut, _lowTo, _highTo;
        private readonly double _foldGain;
        private readonly double _tiltDbOct;
        private readonly bool _extLow, _extHigh;
        private readonly double _binHz;

        public SpectralFolder(int sampleRate, int fftSize,
            double lowCut, double highCut, double lowTo, double highTo,
            double foldGain, double tiltDbOct, bool extLow, bool extHigh)
        {
            _sampleRate = sampleRate;
            _fftSize = fftSize;
            _lowCut = lowCut; _highCut = highCut;
            _lowTo = lowTo; _highTo = highTo;
            _foldGain = foldGain; _tiltDbOct = tiltDbOct;
            _extLow = extLow; _extHigh = extHigh;
            _binHz = (double)sampleRate / fftSize;
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            int n = re.Length;
            int half = n / 2;

            // Iterate lower-half bins only; each folded value is written to
            // the bin and its Hermitian conjugate to the mirror — this keeps
            // the spectrum conjugate-symmetric so the IFFT stays real.
            for (int b = 1; b < half; b++)
            {
                double freq = b * _binHz;
                double donorFreq = 0, gain = 0, phaseScale = 1;
                bool isExtensionBin = false;

                if (_extHigh && freq > _highCut && freq <= _highTo)
                {
                    // High band: fold the upper mid-band down by one octave.
                    donorFreq = freq / 2.0;
                    if (donorFreq < _highCut / 2.0 || donorFreq > _highCut) continue;
                    gain = _foldGain * Math.Pow(2.0,
                        _tiltDbOct / 20.0 * Math.Log2(Math.Max(1.0, freq / _highCut)));
                    phaseScale = 2.0;
                    isExtensionBin = true;
                }
                else if (_extLow && freq >= _lowTo && freq < _lowCut)
                {
                    // Low band: fold the low mid-band down by one octave.
                    donorFreq = freq * 2.0;
                    if (donorFreq < _lowCut || donorFreq > _lowCut * 2.0) continue;
                    gain = _foldGain;
                    phaseScale = 0.5;
                    isExtensionBin = true;
                }
                if (!isExtensionBin) continue;

                int db = (int)Math.Round(donorFreq / _binHz);
                if (db < 1 || db >= half) continue;

                // Folded value: magnitude from donor, phase scaled for
                // harmonic coherence (octave up ⇒ phase ×2, down ⇒ ×0.5).
                double dr = re[db], di = im[db];
                double mag = Math.Sqrt(dr * dr + di * di);
                if (mag < 1e-9) continue;
                double phase = Math.Atan2(di, dr) * phaseScale;
                float vr = (float)(mag * gain * Math.Cos(phase));
                float vi = (float)(mag * gain * Math.Sin(phase));

                int mb = n - b;
                re[b] = vr; im[b] = vi;
                re[mb] = vr; im[mb] = -vi; // conjugate mirror
            }
        }
    }
}

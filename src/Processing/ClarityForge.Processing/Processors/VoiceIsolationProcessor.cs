using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// "Voice isolation" — classical dialogue enhancement: per-bin Wiener
/// spectral subtraction with an adaptive noise-floor tracker, speech-band
/// weighting, and optional stereo centre-focus (mid/side split so centred
/// dialogue survives while diffuse ambience is suppressed).
///
/// This is the honest classical version — it works well on steady noise
/// beds (hiss, room tone, hum residue) and centred speech, and poorly on
/// competing talkers or music. A trained separation model is the Phase C
/// upgrade path; this processor is the deterministic baseline it must beat.
/// </summary>
/// <remarks>
/// The noise floor is tracked per bin as the running minimum of a fast
/// magnitude envelope with a slow upward creep — no VAD needed, adapts
/// during pauses. Deterministic DSP; the residual (input − output) is
/// preserved by the residual bus for forensic audit.
/// </remarks>
public sealed class VoiceIsolationProcessor : IAudioProcessor
{
    /// <summary>STFT size.</summary>
    public int FftSize { get; set; } = 2048;

    /// <summary>Maximum suppression depth in dB — gain floor applied to
    /// noise-dominated bins (e.g. 24 → residual ≈ −24 dB).</summary>
    public double NoiseReductionDb { get; set; } = 24.0;

    /// <summary>Spectral-over-subtraction factor (&gt;1 suppresses more,
    /// at the cost of musical noise).</summary>
    public double OverSubtraction { get; set; } = 2.0;

    /// <summary>Speech band edges in Hz — bins outside get extra attenuation.</summary>
    public double SpeechLoHz { get; set; } = 80.0;
    public double SpeechHiHz { get; set; } = 8000.0;

    /// <summary>Extra attenuation applied outside the speech band, in dB
    /// (negative values cut harder).</summary>
    public double OutOfBandDb { get; set; } = -8.0;

    /// <summary>Stereo only: split mid/side, isolate the mid (centred
    /// dialogue), then attenuate the side by <see cref="SideSuppressionDb"/>.</summary>
    public bool CenterFocus { get; set; } = true;

    /// <summary>Side-channel attenuation in dB when <see cref="CenterFocus"/>
    /// is on (e.g. -6 = ambience sides 6 dB down).</summary>
    public double SideSuppressionDb { get; set; } = -6.0;

    /// <summary>Gain smoothing coefficient per frame (0..1) — lower is
    /// smoother but slower to release.</summary>
    public double GainSmoothing { get; set; } = 0.5;

    public string Id => "voiceiso";
    public string Name => "Voice isolation (dialogue enhance)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0) return new Dictionary<string, object?>();
        int frames = samples.Length / channels;

        if (channels == 2 && CenterFocus)
        {
            // M/S split: mid carries centred dialogue, side carries ambience.
            var mid = new float[frames];
            var side = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                mid[i] = (samples[i * 2] + samples[i * 2 + 1]) * 0.5f;
                side[i] = (samples[i * 2] - samples[i * 2 + 1]) * 0.5f;
            }
            var midMod = MakeModifier(sampleRate, 1);
            var sideMod = MakeModifier(sampleRate, 1);
            var midOut = new float[frames];
            var sideOut = new float[frames];
            Stft.ProcessChannel(mid, midOut, midMod, sampleRate, FftSize, FftSize / 4, WindowType.Hann);
            Stft.ProcessChannel(side, sideOut, sideMod, sampleRate, FftSize, FftSize / 4, WindowType.Hann);
            float sg = (float)Math.Pow(10.0, SideSuppressionDb / 20.0);
            for (int i = 0; i < frames; i++)
            {
                float m = midOut[i], s = sideOut[i] * sg;
                samples[i * 2] = m + s;
                samples[i * 2 + 1] = m - s;
            }
            return Stats(midMod, sideMod, "mid/side");
        }

        var mod = MakeModifier(sampleRate, channels);
        var input = samples.ToArray();
        Stft.ProcessInterleaved(input, samples, channels, mod, sampleRate,
            FftSize, FftSize / 4, WindowType.Hann);
        return Stats(mod, null, channels == 1 ? "mono" : $"{channels}ch");
    }

    private SpectralGate MakeModifier(int sampleRate, int channels) => new(
        FftSize, sampleRate, channels, NoiseReductionDb, OverSubtraction,
        SpeechLoHz, SpeechHiHz, OutOfBandDb, GainSmoothing);

    private Dictionary<string, object?> Stats(SpectralGate a, SpectralGate? b, string mode)
    {
        double mean = a.MeanGainDb;
        long n = a.GainCount;
        if (b is not null) { mean = (mean * n + b.MeanGainDb * b.GainCount) / Math.Max(1, n + b.GainCount); n += b.GainCount; }
        return new Dictionary<string, object?>
        {
            ["mode"] = mode,
            ["fftSize"] = FftSize,
            ["noiseReductionDb"] = NoiseReductionDb,
            ["overSubtraction"] = OverSubtraction,
            ["speechBandHz"] = $"{SpeechLoHz:F0}-{SpeechHiHz:F0}",
            ["centerFocus"] = CenterFocus,
            ["meanGainDb"] = Math.Round(mean, 2),
        };
    }

    /// <summary>Adaptive Wiener spectral-subtraction gate. Per-bin state:
    /// fast magnitude envelope → running-minimum noise floor (slow upward
    /// creep) → decision-directed Wiener gain with band shaping.
    /// State is kept per channel for the ProcessInterleaved path.</summary>
    private sealed class SpectralGate : ISpectralModifier
    {
        private readonly int _fftSize;
        private readonly double _binHz;
        private readonly float _floorGain;
        private readonly float _overSub;
        private readonly float _loBin, _hiBin;
        private readonly float _oobGain;
        private readonly float _smooth;
        private readonly float _normFactor;
        private readonly int _channels;

        private float[][]? _noise;   // [ch][bin] noise magnitude floor
        private float[][]? _sm;      // [ch][bin] fast magnitude envelope
        private float[][]? _gain;    // [ch][bin] smoothed gain
        private double _gainSum;
        private long _gainCount;

        public double MeanGainDb => _gainCount > 0 ? _gainSum / _gainCount : 0;
        public long GainCount => _gainCount;

        public SpectralGate(int fftSize, int sampleRate, int channels, double noiseReductionDb,
            double overSubtraction, double speechLoHz, double speechHiHz,
            double outOfBandDb, double gainSmoothing)
        {
            _fftSize = fftSize;
            _channels = channels;
            _binHz = (double)sampleRate / fftSize;
            _floorGain = (float)Math.Pow(10.0, -noiseReductionDb / 20.0);
            _overSub = (float)overSubtraction;
            _loBin = (float)(speechLoHz / _binHz);
            _hiBin = (float)(speechHiHz / _binHz);
            _oobGain = (float)Math.Pow(10.0, outOfBandDb / 20.0);
            _smooth = (float)gainSmoothing;
            _normFactor = fftSize / 4f;
        }

        private void EnsureState(int channel)
        {
            _noise ??= new float[_channels][];
            _sm ??= new float[_channels][];
            _gain ??= new float[_channels][];
            if (_noise[channel] is null)
            {
                _noise[channel] = new float[_fftSize];
                _sm[channel] = new float[_fftSize];
                _gain[channel] = new float[_fftSize];
                for (int b = 0; b < _fftSize; b++)
                {
                    _noise[channel][b] = float.MaxValue;   // first frame seeds it
                    _gain[channel][b] = 1f;
                }
            }
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            EnsureState(channel);
            var noise = _noise[channel]!;
            var sm = _sm[channel]!;
            var gain = _gain[channel]!;

            for (int b = 1; b < _fftSize; b++)
            {
                float mag = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]) / _normFactor;

                // fast envelope → running-minimum noise floor
                sm[b] += 0.25f * (mag - sm[b]);
                if (sm[b] < noise[b]) noise[b] = sm[b];
                else noise[b] += (sm[b] - noise[b]) * 0.004f;   // ~3 s creep

                float n = noise[b] == float.MaxValue ? mag : noise[b];
                // Wiener gain on power with over-subtraction
                float sigPow = mag * mag;
                float noiPow = n * n * _overSub;
                float post = sigPow / MathF.Max(noiPow, 1e-12f) - 1f;
                if (post < 0f) post = 0f;
                float g = post / (post + 1f);                    // 0..1
                if (g < _floorGain) g = _floorGain;

                // speech-band shaping: cut harder outside the band
                float f = (float)Math.Min(b, _fftSize - b) * (float)_binHz;
                if (f < _loBin || f > _hiBin) g *= _oobGain;

                // temporal smoothing (asymmetric: fast attack, slow release)
                float a = g < gain[b] ? 0.65f : _smooth;
                gain[b] += a * (g - gain[b]);

                float gg = gain[b];
                re[b] *= gg;
                im[b] *= gg;
                if (b <= _fftSize / 2)
                {
                    _gainSum += 20.0 * Math.Log10(Math.Max(gg, 1e-6));
                    _gainCount++;
                }
            }
        }
    }
}

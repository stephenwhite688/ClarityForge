using System;

namespace ClarityForge.Processing;

/// <summary>
/// Windowed-sinc resampler for mono PCM. Blackman-windowed, ~96 taps,
/// normalised — adequate for speech-band content (ASR and speech
/// enhancement models bandlimit internally anyway).
/// </summary>
public static class PcmResampler
{
    public static float[] Resample(float[] mono, int srcRate, int dstRate)
    {
        if (srcRate == dstRate) return mono;
        if (srcRate <= 0 || dstRate <= 0) throw new ArgumentOutOfRangeException(nameof(srcRate));
        double ratio = (double)srcRate / dstRate;
        int outLen = Math.Max(1, (int)Math.Round(mono.Length / ratio));
        var dst = new float[outLen];
        const int half = 48;
        double fc = Math.Min(1.0, (double)dstRate / srcRate) * 0.95;

        for (int i = 0; i < outLen; i++)
        {
            double pos = i * ratio;
            int c = (int)Math.Floor(pos);
            double sum = 0, wsum = 0;
            int j0 = Math.Max(0, c - half), j1 = Math.Min(mono.Length - 1, c + half);
            for (int j = j0; j <= j1; j++)
            {
                double d = (j - pos) * fc;
                double sinc = Math.Abs(d) < 1e-9 ? 1.0 : Math.Sin(Math.PI * d) / (Math.PI * d);
                double u = (j - c + half) / (double)(2 * half);
                double win = 0.42 - 0.5 * Math.Cos(2 * Math.PI * u) + 0.08 * Math.Cos(4 * Math.PI * u);
                double h = sinc * win;
                if (Math.Abs(h) < 1e-5) continue;
                sum += mono[j] * h;
                wsum += h;
            }
            dst[i] = wsum > 1e-9 ? (float)(sum / wsum) : 0f;
        }
        return dst;
    }

    /// <summary>Downmixes interleaved multi-channel PCM to mono.</summary>
    public static float[] ToMono(float[] interleaved, int channels)
    {
        if (channels == 1) return interleaved;
        int frames = interleaved.Length / channels;
        var mono = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            double acc = 0;
            for (int c = 0; c < channels; c++) acc += interleaved[i * channels + c];
            mono[i] = (float)(acc / channels);
        }
        return mono;
    }
}

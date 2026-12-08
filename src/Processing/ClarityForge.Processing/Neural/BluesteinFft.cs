using System;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Neural;

/// <summary>
/// Bluestein chirp-z FFT for arbitrary n (n=960 for the DPDFNet frame).
/// DFT via convolution of chirp-modulated sequences on a power-of-two
/// FFT (m ≥ 2n−1). X[k] = a[k] · Σₙ (x[n]·a[n]) · c[k−n] with
/// a[k]=e^{−iπk²/N}, c[d]=e^{+iπd²/N} (even → symmetric storage).
/// Inverse = conjugate trick + 1/N.
/// </summary>
public sealed class BluesteinFft
{
    private readonly int _n, _m;
    private readonly float[] _aRe, _aIm;       // a[k]
    private readonly float[] _cHatRe, _cHatIm; // FFT_M of kernel c
    private readonly float[] _br, _bi;

    public BluesteinFft(int n)
    {
        _n = n;
        _m = 1;
        while (_m < 2 * n - 1) _m <<= 1;
        _aRe = new float[n]; _aIm = new float[n];
        var cRe = new float[_m]; var cIm = new float[_m];
        _br = new float[_m]; _bi = new float[_m];

        for (int k = 0; k < n; k++)
        {
            double ang = -Math.PI * (double)k * k / n;
            _aRe[k] = (float)Math.Cos(ang);
            _aIm[k] = (float)Math.Sin(ang);
        }
        // c[d] = e^{+iπd²/N}, d ∈ [-(n-1), n-1]; even in d.
        for (int d = 0; d < n; d++)
        {
            double ang = Math.PI * (double)d * d / n;
            float cr = (float)Math.Cos(ang), ci = (float)Math.Sin(ang);
            cRe[d] = cr; cIm[d] = ci;
            if (d > 0) { cRe[_m - d] = cr; cIm[_m - d] = ci; }  // c[-d]=c[d]
        }
        FFT.Compute(cRe, cIm);
        _cHatRe = cRe; _cHatIm = cIm;
    }

    /// <summary>In-place forward DFT (e^{−2πikn/N}) on re/im of length n.</summary>
    public void Forward(float[] re, float[] im) => Run(re, im, inverse: false);

    /// <summary>In-place inverse DFT on re/im of length n (includes 1/n).</summary>
    public void Inverse(float[] re, float[] im) => Run(re, im, inverse: true);

    private void Run(float[] re, float[] im, bool inverse)
    {
        // b[i] = x[i] · a[i]  (inverse path: conj(x)·a, then conj+scale at end)
        if (inverse)
            for (int i = 0; i < _n; i++) im[i] = -im[i];

        Array.Clear(_br); Array.Clear(_bi);
        for (int i = 0; i < _n; i++)
        {
            float xr = re[i], xi = im[i];
            float ar = _aRe[i], ai = _aIm[i];
            _br[i] = xr * ar - xi * ai;
            _bi[i] = xr * ai + xi * ar;
        }
        FFT.Compute(_br, _bi);
        for (int i = 0; i < _m; i++)
        {
            float xr = _br[i], xi = _bi[i];
            _br[i] = xr * _cHatRe[i] - xi * _cHatIm[i];
            _bi[i] = xr * _cHatIm[i] + xi * _cHatRe[i];
        }
        // inverse FFT via conjugation: IFFT(P) = conj(FFT(conj(P)))/m
        for (int i = 0; i < _m; i++) _bi[i] = -_bi[i];
        FFT.Compute(_br, _bi);
        float invM = 1f / _m;
        for (int i = 0; i < _m; i++) _bi[i] = -_bi[i] * invM;
        for (int i = 0; i < _m; i++) _br[i] *= invM;

        // X[k] = a[k] · conv[k], conv = first n of linear convolution
        for (int k = 0; k < _n; k++)
        {
            float vr = _br[k], vi = _bi[k];
            float yr = vr * _aRe[k] - vi * _aIm[k];
            float yi = vr * _aIm[k] + vi * _aRe[k];
            re[k] = yr; im[k] = yi;
        }

        if (inverse)
        {
            // we transformed conj(x): result = conj(DFT(conj x))·... →
            // conjugate back and scale 1/n (the m-scale already applied)
            float invN = 1f / _n;
            for (int k = 0; k < _n; k++)
            {
                re[k] = re[k] * invN;
                im[k] = -im[k] * invN;
            }
        }
    }
}

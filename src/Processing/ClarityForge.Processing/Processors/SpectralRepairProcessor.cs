using System;
using System.Collections.Generic;
using System.Threading;
using AudioForge.DSP.Analysis;

namespace ClarityForge.Processing.Processors;

/// <summary>
/// Spectral repair for dropouts and attenuated regions: detects time-frequency
/// bins whose energy collapses far below the local spectral neighbourhood
/// (edited-out segments, dropouts, narrowband erasures) and reconstructs a
/// plausible magnitude by interpolating from healthy frequency/time
/// neighbours while borrowing the donor bin's phase. Deterministic DSP — the
/// repaired signal is exactly what the residual bus subtracts.
/// </summary>
/// <remarks>
/// Two-pass per chunk: pass 1 snapshots per-bin magnitude and phase, pass 2
/// applies repairs through the <see cref="Stft"/> engine. Chunks are bounded
/// (~<see cref="ChunkSeconds"/>) so memory stays flat on long files.
/// </remarks>
public sealed class SpectralRepairProcessor : IAudioProcessor
{
    /// <summary>STFT size; frequency resolution ~23 Hz at 2048/48k.</summary>
    public int FftSize { get; set; } = 2048;

    /// <summary>
    /// A bin is "dropped" when its magnitude is more than this many dB below
    /// the temporal median for that bin. 18 dB default catches real erasures
    /// without touching natural decays.
    /// </summary>
    public double DepthDb { get; set; } = 18.0;

    /// <summary>
    /// Repaired magnitude is capped at this multiple of the donor estimate to
    /// avoid over-synthesis on genuinely quiet passages. 1.0 = exact donor.
    /// </summary>
    public double MaxBoost { get; set; } = 1.0;

    /// <summary>Analysis chunk length in seconds (bounds snapshot memory).</summary>
    public double ChunkSeconds { get; set; } = 20.0;

    /// <summary>Number of frequency bins on each side used as donors.</summary>
    public int FreqRadius { get; set; } = 2;

    /// <summary>Number of frames before/after used as time donors.</summary>
    public int TimeRadius { get; set; } = 2;

    public string Id => "spectralrepair";
    public string Name => "Spectral repair (dropout interpolation)";

    public IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken)
    {
        if (samples.Length == 0) return new Dictionary<string, object?>();
        int hop = FftSize / 4;
        long frames = samples.Length / channels;
        long chunkFrames = Math.Max(FftSize * 4, (long)(ChunkSeconds * sampleRate));
        int bins = FftSize / 2 + 1;

        long repairedBins = 0;
        long totalBins = 0;

        var mono = new float[frames];
        var proc = new float[frames];

        for (int c = 0; c < channels; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (long i = 0; i < frames; i++) mono[i] = samples[(int)(i * channels + c)];

            for (long chunkStart = 0; chunkStart < frames; chunkStart += chunkFrames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int len = (int)Math.Min(chunkFrames, frames - chunkStart);

                // Pass 1: snapshot magnitudes and phases for this chunk.
                var collector = new SnapshotCollector(bins);
                Stft.ProcessChannel(
                    mono.AsSpan((int)chunkStart, len), proc.AsSpan(0, len),
                    collector, sampleRate, FftSize, hop, WindowType.Hann);

                int nFrames = collector.FrameCount;
                if (nFrames < 4) continue;
                var (refDb, mask) = BuildDropoutMask(
                    collector.Magnitudes, bins, nFrames, DepthDb, FreqRadius);

                // Pass 2: repair through the STFT engine.
                var repairer = new RepairModifier(
                    collector, refDb, mask, nFrames, bins,
                    MaxBoost, FreqRadius, TimeRadius, sampleRate, hop);
                Stft.ProcessChannel(
                    mono.AsSpan((int)chunkStart, len), proc.AsSpan(0, len),
                    repairer, sampleRate, FftSize, hop, WindowType.Hann);

                repairedBins += repairer.RepairedBins;
                totalBins += repairer.TotalBins;

                for (int i = 0; i < len; i++)
                    samples[(int)((chunkStart + i) * channels + c)] = proc[i];
            }
        }

        return new Dictionary<string, object?>
        {
            ["fftSize"] = FftSize,
            ["hop"] = hop,
            ["depthDb"] = DepthDb,
            ["maxBoost"] = MaxBoost,
            ["chunkSeconds"] = ChunkSeconds,
            ["repairedBinFrames"] = repairedBins,
            ["totalBinFrames"] = totalBins,
            ["repairedPercent"] = totalBins > 0 ? 100.0 * repairedBins / totalBins : 0.0,
        };
    }

    /// <summary>
    /// Computes the dropout mask and per-bin reference level.
    /// Two detection modes:
    ///  - Frame collapse: a frame whose mean bin level drops >15 dB below the
    ///    chunk's median frame level is a broadband erasure — all its bins
    ///    with any energy are flagged.
    ///  - Bin dropout: a bin >depthDb below its own temporal median for a
    ///    run of ≥3 frames AND below its same-frame frequency-neighbourhood
    ///    mean — catches narrowband erasures without hitting natural decays.
    /// refDb[f,b] is the healthy reference level used for the repair cap.
    /// All arrays are flattened [f * bins + b].
    /// </summary>
    private static (float[] refDb, bool[] mask) BuildDropoutMask(
        float[,] mags, int bins, int nFrames, double depthDb, int freqRadius)
    {
        const int minRun = 3;
        // dB magnitude matrix.
        var db = new float[nFrames, bins];
        for (int f = 0; f < nFrames; f++)
            for (int b = 0; b < bins; b++)
                db[f, b] = 20f * MathF.Log10(Math.Max(mags[f, b], 1e-8f));

        // ---- Frame collapse detection ----
        var frameMean = new float[nFrames];
        for (int f = 0; f < nFrames; f++)
        {
            double s = 0;
            for (int b = 0; b < bins; b++) s += db[f, b];
            frameMean[f] = (float)(s / bins);
        }
        var sortedFrame = (float[])frameMean.Clone();
        Array.Sort(sortedFrame);
        float frameMedDb = sortedFrame[nFrames / 2];
        var collapsed = new bool[nFrames];
        for (int f = 0; f < nFrames; f++)
            collapsed[f] = frameMean[f] < frameMedDb - 15f;

        // ---- Per-bin temporal median ----
        var binMedDb = new float[bins];
        var col = new float[nFrames];
        for (int b = 0; b < bins; b++)
        {
            for (int f = 0; f < nFrames; f++) col[f] = db[f, b];
            Array.Sort(col);
            binMedDb[b] = col[nFrames / 2];
        }

        // ---- Same-frame frequency-neighbourhood mean (prefix over b) ----
        // freqMean[f,b] = mean of db[f, b-freqRadius .. b+freqRadius].
        var refDb = new float[nFrames * bins];
        var mask = new bool[nFrames * bins];
        var rowPrefix = new double[bins + 1];

        for (int f = 0; f < nFrames; f++)
        {
            rowPrefix[0] = 0;
            for (int b = 0; b < bins; b++) rowPrefix[b + 1] = rowPrefix[b] + db[f, b];
            for (int b = 0; b < bins; b++)
            {
                int lo = Math.Max(0, b - freqRadius), hi = Math.Min(bins, b + freqRadius + 1);
                float fm = (float)((rowPrefix[hi] - rowPrefix[lo]) / (hi - lo));
                refDb[f * bins + b] = collapsed[f] ? binMedDb[b] : fm;
            }
        }

        // ---- Bin dropout: sustained runs below temporal median AND below
        // frequency context ----
        var raw = new bool[nFrames];
        for (int b = 0; b < bins; b++)
        {
            for (int f = 0; f < nFrames; f++)
            {
                if (collapsed[f]) continue; // handled by frame rule below
                int lo = Math.Max(0, b - freqRadius), hi = Math.Min(bins, b + freqRadius + 1);
                // recompute freq mean cheaply: use refDb only when not collapsed
                // (it equals fm in that case)
                float fm = refDb[f * bins + b];
                raw[f] = db[f, b] < binMedDb[b] - depthDb
                      && db[f, b] < fm - (float)(depthDb * 0.6)
                      && binMedDb[b] > -110;
            }
            int runStart = -1;
            for (int f = 0; f <= nFrames; f++)
            {
                bool flagged = f < nFrames && raw[f];
                if (flagged && runStart < 0) runStart = f;
                if (!flagged && runStart >= 0)
                {
                    if (f - runStart >= minRun)
                        for (int k = runStart; k < f; k++) mask[k * bins + b] = true;
                    runStart = -1;
                }
            }
        }

        // ---- Frame collapse: flag every bin carrying energy ----
        for (int f = 0; f < nFrames; f++)
        {
            if (!collapsed[f]) continue;
            for (int b = 0; b < bins; b++)
                if (db[f, b] > -100) mask[f * bins + b] = true;
        }

        return (refDb, mask);
    }

    /// <summary>Pass 1: record |X| and phase per frame/bin.</summary>
    private sealed class SnapshotCollector : ISpectralModifier
    {
        private readonly int _bins;
        private int _frame;
        private float[,]? _mags;
        private float[,]? _phases;

        public float[,] Magnitudes => _mags!;
        public float[,] Phases => _phases!;
        public int FrameCount => _frame;

        public SnapshotCollector(int bins) { _bins = bins; }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            if (_mags is null)
            {
                _mags = new float[256, _bins];
                _phases = new float[256, _bins];
            }
            if (_frame >= _mags.GetLength(0))
            {
                int n = _mags.GetLength(0) * 2;
                var gm = new float[n, _bins];
                var gp = new float[n, _bins];
                Array.Copy(_mags, gm, _mags.Length);
                Array.Copy(_phases!, gp, _phases!.Length);
                _mags = gm; _phases = gp;
            }
            for (int b = 0; b < _bins; b++)
            {
                _mags[_frame, b] = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]);
                _phases![_frame, b] = MathF.Atan2(im[b], re[b]);
            }
            _frame++;
        }
    }

    /// <summary>
    /// Pass 2: bins flagged in the dropout mask get their magnitude rebuilt
    /// from healthy donors and borrow the donor's phase.
    /// </summary>
    private sealed class RepairModifier : ISpectralModifier
    {
        private readonly SnapshotCollector _snap;
        private readonly float[] _localMeanDb;   // flattened [f * bins + b]
        private readonly bool[] _mask;           // flattened [f * bins + b]
        private readonly int _nFrames;
        private readonly int _bins;
        private readonly double _maxBoost;
        private readonly int _freqRadius;
        private readonly int _timeRadius;
        private readonly int _sampleRate;
        private readonly int _hop;
        private readonly int _fftSize;
        private int _frame;

        public long RepairedBins { get; private set; }
        public long TotalBins { get; private set; }

        public RepairModifier(
            SnapshotCollector snap, float[] localMeanDb, bool[] mask,
            int nFrames, int bins,
            double maxBoost, int freqRadius, int timeRadius,
            int sampleRate, int hop)
        {
            _snap = snap; _localMeanDb = localMeanDb; _mask = mask;
            _nFrames = nFrames; _bins = bins;
            _maxBoost = maxBoost;
            _freqRadius = freqRadius; _timeRadius = timeRadius;
            _sampleRate = sampleRate; _hop = hop;
            _fftSize = (bins - 1) * 2;
        }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            int f = Math.Min(_frame, _nFrames - 1);
            int n = re.Length;
            var mags = _snap.Magnitudes;
            var phases = _snap.Phases;

            for (int b = 0; b < n; b++)
            {
                int nb = b < _bins ? b : n - b;
                if (nb >= _bins) continue;
                TotalBins++;
                if (!_mask[f * _bins + nb]) continue;

                float mag = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]);
                float estimate = DonorEstimate(mags, f, nb);
                if (estimate <= 0) continue;
                // Cap reconstruction near the local reference level so quiet
                // passages aren't blasted.
                float cap = (float)(Math.Pow(10.0, (_localMeanDb[f * _bins + nb] + 6.0) / 20.0) * _maxBoost);
                estimate = Math.Min(estimate, cap);
                if (estimate <= mag) continue;

                double phase = NearestPhase(phases, mags, f, nb, out int dtFrames);
                // Advance the donor phase by the bin's expected rotation over
                // dtFrames — exact for stationary sinusoids, the standard
                // phase-vocoder assumption for the rest. dtFrames > 0 means
                // the donor is dtFrames BEFORE the target.
                double binFreq = nb * (double)_sampleRate / _fftSize;
                phase += 2.0 * Math.PI * binFreq * dtFrames * _hop / (double)_sampleRate;
                re[b] = (float)(estimate * Math.Cos(phase));
                im[b] = (float)(estimate * Math.Sin(phase));
                RepairedBins++;
            }
            _frame++;
        }

        private bool IsDonor(float[,] mags, int f, int b)
            => f >= 0 && f < _nFrames && b >= 0 && b < _bins && !_mask[f * _bins + b]
               && mags[f, b] > 1e-7f;

        private float DonorEstimate(float[,] mags, int f, int b)
        {
            Span<float> donors = stackalloc float[32];
            int count = 0;
            for (int db = 1; db <= _freqRadius; db++)
            {
                if (IsDonor(mags, f, b - db)) donors[count++] = mags[f, b - db];
                if (IsDonor(mags, f, b + db)) donors[count++] = mags[f, b + db];
            }
            // Time donors: exponential expansion finds the nearest healthy
            // frame even for deep dropouts; linear pass adds nearby donors.
            for (int dt = 1; dt <= 256 && count < donors.Length - 8; dt *= 2)
            {
                if (IsDonor(mags, f - dt, b)) donors[count++] = mags[f - dt, b];
                if (IsDonor(mags, f + dt, b)) donors[count++] = mags[f + dt, b];
            }
            for (int dt = 1; dt <= _timeRadius && count < donors.Length; dt++)
            {
                if (IsDonor(mags, f - dt, b)) donors[count++] = mags[f - dt, b];
                if (IsDonor(mags, f + dt, b)) donors[count++] = mags[f + dt, b];
            }
            if (count == 0) return 0f;
            var arr = donors[..count].ToArray();
            Array.Sort(arr);
            return arr[count / 2];
        }

        /// <summary>
        /// Finds the nearest healthy donor's phase. <paramref name="dtFrames"/>
        /// is the signed frame distance: positive when the donor precedes the
        /// target (phase must be advanced), negative when it follows.
        /// </summary>
        private double NearestPhase(float[,] phases, float[,] mags, int f, int b, out int dtFrames)
        {
            for (int d = 1; d <= _freqRadius * 2; d++)
            {
                if (IsDonor(mags, f, b - d)) { dtFrames = 0; return phases[f, b - d]; }
                if (IsDonor(mags, f, b + d)) { dtFrames = 0; return phases[f, b + d]; }
            }
            for (int dt = 1; dt <= 256; dt *= 2)
            {
                if (IsDonor(mags, f - dt, b)) { dtFrames = dt; return phases[f - dt, b]; }
                if (IsDonor(mags, f + dt, b)) { dtFrames = -dt; return phases[f + dt, b]; }
            }
            dtFrames = 0;
            return 0.0;
        }
    }
}

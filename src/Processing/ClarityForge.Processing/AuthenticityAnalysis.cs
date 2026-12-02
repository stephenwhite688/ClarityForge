using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AudioForge.Analysis;
using AudioForge.IO.Codecs;

namespace ClarityForge.Processing;

/// <summary>
/// Results of the pre-processing authenticity checks: container/codec
/// forensics, splice detection, and ENF grid analysis. All findings are
/// computed on the decoded input before any restoration is applied.
/// </summary>
public sealed class AuthenticityReport
{
    // ---- Container / codec forensics ----
    public string? ContainerFormat { get; set; }
    public string? CodecHint { get; set; }
    public bool? LossySource { get; set; }
    public List<string> EncoderHints { get; } = new();
    public List<string> ContainerObservations { get; } = new();
    public int? ContainerElementCount { get; set; }

    // ---- MP3 structural forensics (null for non-MP3 inputs) ----
    public bool? Mp3LooksValid { get; set; }
    public int? Mp3FrameCount { get; set; }
    public bool? Mp3IsVbr { get; set; }
    public string? Mp3EncoderString { get; set; }
    public List<string> Mp3Anomalies { get; } = new();

    // ---- Splice / micro-edit detection ----
    public int? SpliceCandidateCount { get; set; }
    public List<double> TopSpliceTimesSeconds { get; set; } = new();

    // ---- ENF grid analysis ----
    public bool? EnfDetected { get; set; }
    public double? EnfGridHz { get; set; }
    public double? EnfMeanFrequencyHz { get; set; }
    public double? EnfConfidence { get; set; }
    public int? EnfSpliceSuspects { get; set; }
    public bool? EnfInsufficientSignal { get; set; }

    // ---- Synthetic / deepfake speech screening (heuristic) ----
    public double? SyntheticScore { get; set; }
    public double? SyntheticVoicedPercent { get; set; }
    public double? SyntheticPhaseCoherence { get; set; }
    public List<string> SyntheticFlags { get; } = new();
}

/// <summary>
/// Runs the Track-E authenticity checks against an input file: container
/// inspection, MP3 frame forensics, splice detection, and ENF extraction.
/// </summary>
public static class AuthenticityAnalysis
{
    /// <summary>
    /// Runs all authenticity checks. Container checks are cheap; the PCM
    /// analyses (splice + ENF) cost roughly real-time-to-a-few× on long files.
    /// </summary>
    public static AuthenticityReport Run(
        string inputPath, float[] samples, int channels, int sampleRate,
        CancellationToken cancellationToken = default)
    {
        var result = new AuthenticityReport();

        // ---- Container forensics (always cheap) ----
        try
        {
            var c = FileForensics.Inspect(inputPath);
            result.ContainerFormat = c.Format;
            result.CodecHint = c.CodecHint;
            result.LossySource = c.LossySource;
            result.ContainerElementCount = c.Elements.Count;
            foreach (var e in c.Encoders.Take(8))
                result.EncoderHints.Add($"{e.Source}={e.Value}");
            foreach (var o in c.Observations.Take(16))
                result.ContainerObservations.Add(o);
        }
        catch { /* forensics must never fail the pipeline */ }

        // ---- MP3 structural forensics ----
        if (inputPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var m = Mp3Forensics.Analyze(inputPath);
                result.Mp3LooksValid = m.LooksLikeMp3;
                result.Mp3FrameCount = m.FrameCount;
                result.Mp3IsVbr = m.IsVbr;
                result.Mp3EncoderString = m.EncoderString ?? m.LameVersion;
                foreach (var a in m.Anomalies.Take(12)) result.Mp3Anomalies.Add(a);
            }
            catch { }
        }

        // ---- Splice / micro-edit detection on decoded PCM ----
        try
        {
            var splice = new SpliceDetector().Analyze(samples, channels, sampleRate);
            result.SpliceCandidateCount = splice.Candidates.Count;
            result.TopSpliceTimesSeconds = splice.Candidates
                .OrderByDescending(c => c.Score)
                .Take(10)
                .Select(c => Math.Round(c.TimeSeconds, 3))
                .ToList();
        }
        catch { }

        // ---- ENF extraction (decimated to ~1 kHz for speed) ----
        try
        {
            int decim = Math.Max(1, sampleRate / 1000);
            var enfIn = DecimateForEnf(samples, channels, decim);
            if (enfIn.Length > 48000) // need > ~1s at 1kHz... actually EnfAnalyzer needs >=1s usable
            {
                var enf = EnfAnalyzer.Analyze(enfIn, channels, sampleRate / decim);
                result.EnfDetected = !enf.InsufficientSignal;
                result.EnfGridHz = enf.GridHz;
                result.EnfMeanFrequencyHz = enf.MeanFrequencyHz;
                result.EnfConfidence = Math.Round(enf.Confidence, 3);
                result.EnfSpliceSuspects = enf.SpliceSuspects.Count;
                result.EnfInsufficientSignal = enf.InsufficientSignal;
            }
            else
            {
                result.EnfInsufficientSignal = true;
            }
        }
        catch { }

        // ---- Synthetic / cloned-speech screening ----
        // Heuristic only — flags candidates for analyst review.
        try
        {
            var synIn = BuildSyntheticWindow(samples, channels, sampleRate);
            if (synIn.Length > 0)
            {
                var syn = SyntheticSpeechAnalyzer.Analyze(synIn, channels, sampleRate);
                if (!syn.InsufficientSignal)
                {
                    result.SyntheticScore = syn.SyntheticScore;
                    result.SyntheticVoicedPercent = syn.VoicedPercent;
                    result.SyntheticPhaseCoherence = syn.PhaseCoherence;
                    foreach (var f in syn.Flags.Take(8)) result.SyntheticFlags.Add(f);
                }
            }
        }
        catch { }

        return result;
    }

    /// <summary>
    /// Builds a bounded analysis window for the synthetic-speech screen:
    /// up to four 30-second segments spaced evenly through the file,
    /// separated by short silences. Caps cost on long recordings while
    /// sampling programme material across the whole duration.
    /// </summary>
    private static float[] BuildSyntheticWindow(
        float[] samples, int channels, int sampleRate)
    {
        long totalFrames = samples.Length / channels;
        const double segSec = 30.0;
        long segFrames = (long)(segSec * sampleRate);
        if (totalFrames <= segFrames * 4)
            return samples; // short file: analyse whole

        int segs = 4;
        var parts = new List<float[]>();
        for (int s = 0; s < segs; s++)
        {
            // Evenly spaced: segment centres at (s+0.5)/segs of duration.
            double centre = (s + 0.5) / segs;
            long start = (long)(centre * totalFrames - segFrames / 2);
            start = Math.Clamp(start, 0, totalFrames - segFrames);
            int count = (int)(segFrames * channels);
            var seg = new float[count];
            Array.Copy(samples, (int)(start * channels), seg, 0, count);
            parts.Add(seg);
            // 0.25 s silence separator (except after last).
            if (s < segs - 1)
                parts.Add(new float[(int)(0.25 * sampleRate) * channels]);
        }
        return parts.SelectMany(p => p).ToArray();
    }

    /// <summary>
    /// Crude boxcar decimation for ENF: averages <paramref name="decim"/> samples
    /// per output sample, which also low-passes above ~fs/(2·decim). ENF lives
    /// at 50/60 Hz so a ~500 Hz effective rate is ample and ~48× faster.
    /// </summary>
    private static float[] DecimateForEnf(float[] interleaved, int channels, int decim)
    {
        long frames = interleaved.Length / channels;
        long outFrames = frames / decim;
        if (outFrames <= 0) return Array.Empty<float>();
        var mono = new float[outFrames * channels];
        // Average per channel over each decimation block.
        for (long f = 0; f < outFrames; f++)
        {
            long startSample = f * decim * channels;
            for (int c = 0; c < channels; c++)
            {
                double sum = 0;
                for (int k = 0; k < decim; k++)
                    sum += interleaved[(int)(startSample + (long)k * channels + c)];
                mono[f * channels + c] = (float)(sum / decim);
            }
        }
        return mono;
    }
}

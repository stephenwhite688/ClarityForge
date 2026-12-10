using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AudioForge.Analysis;
using AudioForge.Core.Provenance;
using AudioForge.IO;
using AudioForge.IO.Codecs;

namespace ClarityForge.Processing;

/// <summary>Progress stage reported during a pipeline run.</summary>
public enum PipelineStage
{
    Reading,
    Analysing,
    Processing,
    Writing,
    Complete,
}

/// <summary>Progress notification for UI/CLI consumers.</summary>
public sealed record PipelineProgress(PipelineStage Stage, string Message, double Fraction);

/// <summary>
/// Orchestrates a restoration run: decode → forensic analysis →
/// process chain → re-analysis → encode → forensic report.
/// </summary>
public sealed class RestorationPipeline
{
    private readonly RestorationOptions _options;

    public RestorationPipeline(RestorationOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Runs the full pipeline on one file.
    /// </summary>
    /// <returns>The forensic report describing the run.</returns>
    public async Task<ForensicReport> RunAsync(
        string inputPath, string outputPath,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(inputPath))
            throw new FileNotFoundException("Input file not found.", inputPath);

        string inputSha = await Sha256FileAsync(inputPath, cancellationToken);
        var trust = CodecManager.GetTrustForFile(inputPath);
        var readCodec = CodecManager.GetCodecForExtension(inputPath);
        if (readCodec is null || !readCodec.CanRead)
            throw new NotSupportedException($"No readable codec for: {inputPath}");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        // Append-only hash-chained audit trail alongside the output.
        using var audit = _options.WriteAuditTrail
            ? new AuditLog(Path.GetFullPath(outputPath) + ".audit.jsonl")
            : null;
        string? auditPath = audit?.Path;

        progress?.Report(new(PipelineStage.Reading, "Decoding input", 0));

        var (samples, channels, sampleRate, totalFrames, inputProv) =
            await ReadAllSamplesAsync(inputPath, cancellationToken);

        audit?.Record("ingest", "pipeline", new
        {
            inputPath = Path.GetFullPath(inputPath),
            sha256 = inputSha,
            codec = trust?.CodecName,
            backend = trust?.Backend,
            verifiedDecoder = trust?.VerifiedDecoder,
            sampleRate,
            channels,
            totalFrames,
        });

        // Pristine PCM copy for residual-audition / STOI — processors mutate
        // the buffer in place, so clone before the chain runs.
        float[]? pristineInput = (_options.WriteResidualBus || _options.ComputeStoi)
            ? (float[])samples.Clone()
            : null;

        progress?.Report(new(PipelineStage.Analysing, "Pre-analysis", 0.1));
        var before = Snapshot(samples, channels, sampleRate, cancellationToken);

        AuthenticityReport? authenticity = null;
        if (_options.RunAuthenticityChecks)
        {
            progress?.Report(new(PipelineStage.Analysing, "Authenticity checks", 0.12));
            authenticity = AuthenticityAnalysis.Run(
                inputPath, samples, channels, sampleRate, cancellationToken);
        }

        var report = new ForensicReport
        {
            InputPath = Path.GetFullPath(inputPath),
            InputSha256 = inputSha,
            DecoderName = trust?.CodecName,
            DecoderBackend = trust?.Backend,
            DecoderVerified = trust?.VerifiedDecoder,
            SampleRate = sampleRate,
            Channels = channels,
            DurationSeconds = (double)totalFrames / sampleRate,
            OutputPath = Path.GetFullPath(outputPath),
            OutputSha256 = "",
            OutputCodec = null,
            Before = before,
            Authenticity = authenticity,
            InputFrameHashAlgorithm = inputProv.Algorithm,
            InputFrameChainHead = inputProv.ChainHeadHash,
            InputFramesHashed = inputProv.FramesHashed,
            AuditLogPath = auditPath,
            CaseId = _options.CaseId,
            Examiner = _options.Examiner,
        };
        if (_options.CaseId is not null || _options.Examiner is not null)
            audit?.Record("case", "pipeline", new { _options.CaseId, _options.Examiner });

        // ---- Input spectrogram (pre-processing; samples still pristine) ----
        if (_options.GenerateSpectrograms)
        {
            try
            {
                report.SpectrogramBeforePng = Analysis.SpectrogramRenderer.RenderPng(
                    samples, channels, sampleRate);
            }
            catch { /* spectrograms are presentation, never fatal */ }
        }

        // ---- Acoustic event index (input, pre-processing) ----
        if (_options.BuildEventIndex)
        {
            try
            {
                var events = AudioForge.Analysis.EventIndexer.Analyze(
                    samples, channels, sampleRate);
                string eventsPath = Path.ChangeExtension(outputPath, null) + ".events.json";
                await File.WriteAllTextAsync(eventsPath,
                    JsonSerializer.Serialize(events,
                        new JsonSerializerOptions { WriteIndented = false }),
                    cancellationToken);
                report.EventIndexPath = eventsPath;
                report.EventCountsByType = new Dictionary<string, int>(events.CountsByType);
                // CSV companion for spreadsheet/case-management import.
                string csvPath = Path.ChangeExtension(eventsPath, ".csv");
                await File.WriteAllTextAsync(csvPath,
                    AudioForge.Analysis.EventIndexer.ToCsv(events),
                    cancellationToken);
                report.EventIndexCsvPath = csvPath;
                audit?.Record("events.index", "pipeline", new
                {
                    eventsPath = Path.GetFullPath(eventsPath),
                    csvPath = Path.GetFullPath(csvPath),
                    frames = events.FrameCount,
                    counts = events.CountsByType,
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Warnings.Add($"Event indexing failed: {ex.Message}");
            }
        }

        // ---- Speaker voiceprint index (input, pre-processing) ----
        if (_options.BuildSpeakerIndex)
        {
            try
            {
                var segs = AudioForge.Analysis.SpeakerIndexer.Index(samples, channels, sampleRate);
                string spkPath = Path.ChangeExtension(outputPath, null) + ".speakers.json";
                await File.WriteAllTextAsync(spkPath,
                    JsonSerializer.Serialize(segs.Select(s => new
                    {
                        s.SegmentIndex,
                        s.Print.StartSeconds,
                        s.Print.DurationSeconds,
                        s.Print.MedianPitchHz,
                        s.Print.PitchCv,
                        s.Print.VoicedFraction,
                        s.Print.SpectralCentroidHz,
                        s.Print.TelephoneBandFraction,
                        s.Print.SpectralFlatness,
                    }), new JsonSerializerOptions { WriteIndented = false }),
                    cancellationToken);
                report.SpeakerIndexPath = spkPath;
                audit?.Record("speakers.index", "pipeline", new
                {
                    speakersPath = Path.GetFullPath(spkPath),
                    segments = segs.Count,
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Warnings.Add($"Speaker indexing failed: {ex.Message}");
            }
        }

        // ---- Process chain (default order, or ChainOrder override) ----
        var processors = BuildProcessorList(_options);

        int step = 0, totalSteps = processors.Count(p => p.Proc is not null);
        foreach (var (proc, _) in processors)
        {
            if (proc is null) continue;
            step++;
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new(PipelineStage.Processing,
                $"{proc.Name} ({step}/{totalSteps})", 0.2 + 0.5 * step / Math.Max(1, totalSteps)));

            try
            {
                var stats = proc.Process(samples, channels, sampleRate, cancellationToken);
                report.Chain.Add(new ProcessRecord { Id = proc.Id, Name = proc.Name, Stats = stats });
                audit?.Record("process.apply", proc.Id, new { name = proc.Name, applied = true, stats });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Warnings.Add($"{proc.Name} failed: {ex.Message}");
                report.Chain.Add(new ProcessRecord
                {
                    Id = proc.Id, Name = proc.Name,
                    Stats = new Dictionary<string, object?> { ["error"] = ex.Message },
                });
                audit?.Record("process.apply", proc.Id, new { name = proc.Name, applied = false, error = ex.Message });
            }
        }

        // ---- Residual audition bus + intelligibility metric ----
        // Computed on the length-preserving chain output, before any
        // length-changing stage (time-stretch).
        float[] chainOutput = samples;
        if (pristineInput is not null)
        {
            try
            {
                report.Residual = Analysis.ResidualAnalysis.Analyze(
                    pristineInput, chainOutput, channels, sampleRate, cancellationToken);
                if (_options.ComputeStoi)
                    report.StoiInputToOutput = Analysis.StoiMetric.Compute(
                        pristineInput, chainOutput, sampleRate, channels, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Warnings.Add($"Residual/STOI analysis failed: {ex.Message}");
            }
        }

        // ---- Optional WSOLA time-stretch (pitch-locked, changes length) ----
        if (_options.TimeStretchRate is { } stretchRate && Math.Abs(stretchRate - 1.0) > 1e-6)
        {
            try
            {
                var ts = new AudioForge.DSP.TimeStretchNode(sampleRate, channels);
                // ProcessBlock auto-prepares with _ch.Length (=0→1 channel);
                // prepare explicitly so multichannel input stays per-channel.
                ts.Prepare(new AudioForge.Core.AudioFormat(sampleRate, channels, true, 32));
                ts.TrySetParameter("time.stretch", (float)stretchRate);
                var head = ts.ProcessBlock(samples, samples.Length / channels);
                var tail = ts.Flush();
                var combined = new float[head.Length + tail.Length];
                Array.Copy(head, combined, head.Length);
                Array.Copy(tail, 0, combined, head.Length, tail.Length);
                int inFrames = samples.Length / channels;
                samples = combined;
                report.Chain.Add(new ProcessRecord
                {
                    Id = "timestretch",
                    Name = $"Time stretch {stretchRate:F2}x (WSOLA)",
                    Stats = new Dictionary<string, object?>
                    {
                        ["rate"] = stretchRate,
                        ["inputFrames"] = inFrames,
                        ["outputFrames"] = samples.Length / channels,
                    },
                });
                audit?.Record("process.apply", "timestretch", new
                {
                    rate = stretchRate, inputFrames = inFrames,
                    outputFrames = samples.Length / channels,
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Warnings.Add($"Time stretch failed: {ex.Message}");
            }
        }

        // ---- Output spectrogram (final PCM) ----
        if (_options.GenerateSpectrograms)
        {
            try
            {
                report.SpectrogramAfterPng = Analysis.SpectrogramRenderer.RenderPng(
                    samples, channels, sampleRate);
            }
            catch { }
        }

        // Frame-chain hash of the final processed PCM — proves what the
        // encoders saw.
        var outHasher = new FrameChainHasher();
        outHasher.SetFormat(sampleRate, channels);
        outHasher.ProcessAll(samples);
        var outputProv = outHasher.Finish();
        report.OutputFrameChainHead = outputProv.ChainHeadHash;
        report.OutputFramesHashed = outputProv.FramesHashed;

        progress?.Report(new(PipelineStage.Analysing, "Post-analysis", 0.72));
        report.After = Snapshot(samples, channels, sampleRate, cancellationToken);

        // ---- Encode ----
        progress?.Report(new(PipelineStage.Writing, "Writing output", 0.8));

        var outCodec = CodecManager.GetCodecForExtension(outputPath);
        if (outCodec is null || !outCodec.CanWrite)
            throw new NotSupportedException($"No writable codec for: {outputPath}");

        var outStream = CreateOutputStream(samples, channels, sampleRate,
            samples.Length / channels);

        // WAV outputs get the forensic evidence payload embedded: BWF bext
        // coding history + a CFGR chunk carrying the reproducible chain JSON.
        WavMetadata? wavMeta = null;
        if (_options.EmbedEvidenceInOutput && outCodec is WavCodec)
        {
            wavMeta = BuildWavMetadata(report);
            report.EvidenceEmbeddedInOutput = true;
        }

        if (outCodec is WavCodec wavCodec)
            await wavCodec.WriteAsync(outputPath, outStream, wavMeta,
                _options.OutputBitDepth, false, DitherMode.Tpdf, cancellationToken);
        else
            await outCodec.WriteAsync(outputPath, outStream, cancellationToken);
        report.OutputCodec = outCodec.Name;

        report.OutputSha256 = await Sha256FileAsync(outputPath, cancellationToken);

        audit?.Record("export", "pipeline", new
        {
            outputPath = Path.GetFullPath(outputPath),
            sha256 = report.OutputSha256,
            codec = outCodec.Name,
            bitDepth = outCodec is WavCodec ? _options.OutputBitDepth : (int?)null,
            evidenceEmbedded = report.EvidenceEmbeddedInOutput,
        });

        // ---- Residual WAV (input − output) for the audition bus ----
        if (_options.WriteResidualBus && pristineInput is not null
            && report.Residual is not null)
        {
            try
            {
                var residual = Analysis.ResidualAnalysis.ExtractResidual(
                    pristineInput, chainOutput, channels);
                string residualPath = Path.ChangeExtension(outputPath, null) + ".residual.wav";
                var resStream = AudioStream.CreateStreaming(
                    sampleRate, channels, residual.Length / channels,
                    MakeResidualReader(residual, channels));
                await new WavCodec().WriteAsync(residualPath, resStream, null,
                    _options.OutputBitDepth, false, DitherMode.Tpdf, cancellationToken);
                report.ResidualPath = residualPath;
                // Per-frame residual energy — the confidence-overlay data.
                var (times, dbfs) = Analysis.ResidualAnalysis.FrameEnergySeries(
                    residual, channels, sampleRate);
                var csv = new System.Text.StringBuilder("time_s,residual_dbfs\n");
                for (int i = 0; i < times.Length; i++)
                    csv.Append(times[i].ToString("F3", System.Globalization.CultureInfo.InvariantCulture))
                       .Append(',')
                       .Append(dbfs[i].ToString("F2", System.Globalization.CultureInfo.InvariantCulture))
                       .Append('\n');
                string energyPath = Path.ChangeExtension(residualPath, ".csv");
                await File.WriteAllTextAsync(energyPath, csv.ToString(), cancellationToken);
                report.ResidualEnergyPath = energyPath;
                audit?.Record("residual.write", "pipeline", new
                {
                    residualPath = Path.GetFullPath(residualPath),
                    energyPath = Path.GetFullPath(energyPath),
                    removedEnergyDb = report.Residual.RemovedEnergyDb,
                    speechBandFraction = report.Residual.SpeechBandFraction,
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Warnings.Add($"Residual WAV write failed: {ex.Message}");
            }
        }

        progress?.Report(new(PipelineStage.Complete, "Done", 1.0));
        return report;
    }

    private static Func<float[], int, int> MakeResidualReader(float[] residual, int channels)
    {
        long cursor = 0;
        long totalFrames = residual.Length / channels;
        return (dest, count) =>
        {
            long remaining = totalFrames - cursor;
            int frames = (int)Math.Min(count, remaining);
            if (frames <= 0) return 0;
            Array.Copy(residual, (int)(cursor * channels), dest, 0, frames * channels);
            cursor += frames;
            return frames;
        };
    }

    /// <summary>Decodes a file fully into an interleaved float buffer,
    /// hashing the decoded PCM into a tamper-evident frame chain.</summary>
    private static async Task<(float[] Samples, int Channels, int SampleRate, long TotalFrames, ProvenanceSummary InputProv)>
        ReadAllSamplesAsync(string path, CancellationToken ct)
    {
        using var stream = await CodecManager.ReadAsync(path, ct);
        int channels = stream.Channels;
        int sampleRate = stream.SampleRate;
        long totalFrames = stream.TotalFrames;

        if (totalFrames <= 0 || totalFrames > int.MaxValue / channels)
            throw new NotSupportedException(
                $"File too large for in-memory processing: {totalFrames} frames.");

        var hasher = new FrameChainHasher();
        hasher.SetFormat(sampleRate, channels);

        var buffer = new float[(int)(totalFrames * channels)];
        int filled = 0;
        var scratch = new float[1 << 18]; // frames per read
        while (filled < buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            int frames = stream.ReadFramesInto(scratch,
                Math.Min(scratch.Length / channels, (buffer.Length - filled) / channels));
            if (frames <= 0) break;
            hasher.ProcessBlock(scratch.AsSpan(0, frames * channels));
            Array.Copy(scratch, 0, buffer, filled, frames * channels);
            filled += frames * channels;
        }
        if (filled < buffer.Length)
            Array.Resize(ref buffer, filled);
        var prov = hasher.Finish();
        hasher.Dispose();
        return (buffer, channels, sampleRate, totalFrames, prov);
    }

    /// <summary>
    /// Builds the forensic evidence payload embedded in WAV outputs:
    /// BWF bext coding history + LIST-INFO tags + a CFGR chunk carrying the
    /// reproducible processing chain as JSON.
    /// </summary>
    private static WavMetadata BuildWavMetadata(ForensicReport report)
    {
        var chainJson = JsonSerializer.SerializeToNode(report.Chain, JsonOpts);
        var beforeJson = JsonSerializer.SerializeToNode(report.Before, JsonOpts);
        var afterJson = JsonSerializer.SerializeToNode(report.After, JsonOpts);

        var evidence = new JsonObject
        {
            ["tool"] = report.Tool,
            ["version"] = report.ToolVersion,
            ["timestampUtc"] = report.TimestampUtc,
            ["input"] = new JsonObject
            {
                ["path"] = report.InputPath,
                ["sha256"] = report.InputSha256,
                ["decoder"] = report.DecoderName,
                ["backend"] = report.DecoderBackend,
                ["verifiedDecoder"] = report.DecoderVerified,
            },
            ["format"] = new JsonObject
            {
                ["sampleRate"] = report.SampleRate,
                ["channels"] = report.Channels,
                ["durationSeconds"] = report.DurationSeconds,
            },
            ["frameHash"] = new JsonObject
            {
                ["algorithm"] = report.InputFrameHashAlgorithm,
                ["inputChainHead"] = report.InputFrameChainHead,
                ["outputChainHead"] = report.OutputFrameChainHead,
                ["inputFrames"] = report.InputFramesHashed,
                ["outputFrames"] = report.OutputFramesHashed,
            },
            ["chain"] = chainJson,
            ["before"] = beforeJson,
            ["after"] = afterJson,
        };

        var processList = report.Chain.Count > 0
            ? string.Join(">", report.Chain.Select(c => c.Id))
            : "none";

        var md = new WavMetadata
        {
            Software = $"{report.Tool} {report.ToolVersion}",
            Bext = new BextInfo
            {
                Description = Path.GetFileName(report.InputPath),
                Originator = report.Tool,
                OriginatorReference = report.InputSha256,
                CodingHistory = $"{report.Tool}:{processList}",
            },
        };
        md.InfoTags["INAM"] = Path.GetFileNameWithoutExtension(report.InputPath) ?? "audio";
        md.InfoTags["ICMT"] = $"Restored by {report.Tool} {report.ToolVersion}";
        md.ExtraChunks.Add(("CFGR",
            Encoding.UTF8.GetBytes(evidence.ToJsonString())));
        return md;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Wraps a processed buffer as a readable AudioStream for encoders.</summary>
    private static AudioStream CreateOutputStream(
        float[] samples, int channels, int sampleRate, long totalFrames)
    {
        long cursor = 0;
        return AudioStream.CreateStreaming(
            sampleRate, channels, totalFrames,
            (dest, count) =>
            {
                long remaining = totalFrames - cursor;
                int frames = (int)Math.Min(count, remaining);
                if (frames <= 0) return 0;
                Array.Copy(samples, (int)(cursor * channels), dest, 0, frames * channels);
                cursor += frames;
                return frames;
            });
    }

    private static AnalysisSnapshot Snapshot(
        float[] samples, int channels, int sampleRate, CancellationToken ct)
    {
        var snap = new AnalysisSnapshot();
        try
        {
            var loud = ForensicAnalysis.MeasureLoudness(samples, channels, sampleRate, ct);
            snap.IntegratedLufs = double.IsNaN(loud.IntegratedLufs) ? null : loud.IntegratedLufs;
            snap.MaxShortTermLufs = double.IsNaN(loud.MaxShortTermLufs) ? null : loud.MaxShortTermLufs;
            snap.LraLufs = double.IsNaN(loud.LraLufs) ? null : loud.LraLufs;
            snap.TruePeakDbTp = double.IsNegativeInfinity(loud.TruePeakDbTp) ? null : loud.TruePeakDbTp;
            snap.SamplePeakDbfs = double.IsNegativeInfinity(loud.SamplePeakDbfs) ? null : loud.SamplePeakDbfs;
        }
        catch { /* measurement failure is not fatal to the report */ }

        try
        {
            var hum = ForensicAnalysis.DetectHum(samples, channels, sampleRate);
            snap.HumFundamentalHz = hum.FundamentalHz > 0 ? hum.FundamentalHz : null;
            snap.HumConfidence = hum.Confidence > 0 ? hum.Confidence : null;
            snap.HumHarmonics = hum.HarmonicCount;
        }
        catch { }

        try
        {
            var clips = ForensicAnalysis.MeasureClipping(samples, channels);
            snap.ClippedSamples = clips.ClippedSamples;
            snap.LongestClipRunFrames = clips.LongestRunFrames;
        }
        catch { }

        try
        {
            snap.NoiseFloorDb = ForensicAnalysis.MeasureNoiseFloorDb(samples, channels, sampleRate);
        }
        catch { }

        return snap;
    }

    /// <summary>Ordered processor list for an options object — the same
    /// list the pipeline runs, also used for region-scoped enhancement so
    /// pin-region runs honour the UI chain order.</summary>
    public static List<(IAudioProcessor? Proc, string Stage)> BuildProcessorList(RestorationOptions options)
    {
        var processors = new List<(IAudioProcessor? Proc, string Stage)>
        {
            (options.Declip, "declip"),
            (options.Declick, "declick"),
            (options.Decrackle, "decrackle"),
            (options.Dethump, "dethump"),
            (options.SpectralRepair, "spectralrepair"),
            (options.ToneNotch, "tonenotch"),
            (options.Dehum, "dehum"),
            (options.Dehiss, "dehiss"),
            (options.Dereverb, "dereverb"),
            (options.VoiceIsolation, "voiceiso"),
            (options.NeuralDenoise, "neuraldenoise"),
            (options.AdaptiveComb, "adaptivecomb"),
            (options.WhisperBoost, "whisperboost"),
            (options.BandwidthExtension, "bandwidthext"),
            (options.EqMatch, "eqmatch"),
            (options.Loudness, "loudnorm"),
            (options.Ambisonics, "ambisonics"),
            (options.SpeakerSeparation, "speakersep"),
        };

        if (options.ChainOrder is { Count: > 0 } order)
        {
            var pos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < order.Count; i++)
                pos.TryAdd(order[i], i);
            // Stable sort: listed processors by requested position, the
            // rest keep default order at the end.
            processors = processors
                .OrderBy(p => pos.TryGetValue(p.Proc?.Id ?? "", out var pi)
                    ? pi : int.MaxValue)
                .ToList();
        }
        return processors;
    }

    private static async Task<string> Sha256FileAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

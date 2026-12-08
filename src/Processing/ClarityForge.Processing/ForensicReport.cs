using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using AudioForge.Analysis;
using AudioForge.IO.Codecs;

namespace ClarityForge.Processing;

/// <summary>
/// One step in the forensic chain — what ran, with which parameters,
/// and what it reported.
/// </summary>
public sealed class ProcessRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required IDictionary<string, object?> Stats { get; init; }
}

/// <summary>Measurement snapshot taken before or after the chain.</summary>
public sealed class AnalysisSnapshot
{
    public double? IntegratedLufs { get; set; }
    public double? MaxShortTermLufs { get; set; }
    public double? LraLufs { get; set; }
    public double? TruePeakDbTp { get; set; }
    public double? SamplePeakDbfs { get; set; }
    public double? HumFundamentalHz { get; set; }
    public double? HumConfidence { get; set; }
    public int? HumHarmonics { get; set; }
    public long? ClippedSamples { get; set; }
    public int? LongestClipRunFrames { get; set; }
    public double? NoiseFloorDb { get; set; }
}

/// <summary>
/// The forensic report: a self-contained record of what was done to a
/// file — hashes, decoder provenance, measurements before and after,
/// and every process applied with its parameters and statistics.
/// Serialises to JSON via <see cref="ToJson"/>.
/// </summary>
public sealed class ForensicReport
{
    public string Tool { get; set; } = "ClarityForge";
    public string ToolVersion { get; set; } = typeof(ForensicReport).Assembly.GetName().Version?.ToString() ?? "0.1.0";

    /// <summary>Case identifier from the operator (chain of custody).</summary>
    public string? CaseId { get; set; }

    /// <summary>Examiner name from the operator.</summary>
    public string? Examiner { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    // Input provenance
    public required string InputPath { get; set; }
    public required string InputSha256 { get; set; }
    public string? DecoderName { get; set; }
    public string? DecoderBackend { get; set; }
    public bool? DecoderVerified { get; set; }
    public required int SampleRate { get; set; }
    public required int Channels { get; set; }
    public required double DurationSeconds { get; set; }

    // Output provenance
    public required string OutputPath { get; set; }
    public required string OutputSha256 { get; set; }
    public string? OutputCodec { get; set; }

    // Frame-level cryptographic provenance (SHA3-256 chain over decoded PCM)
    public string? InputFrameHashAlgorithm { get; set; }
    public string? InputFrameChainHead { get; set; }
    public long? InputFramesHashed { get; set; }
    public string? OutputFrameChainHead { get; set; }
    public long? OutputFramesHashed { get; set; }

    /// <summary>Path to the append-only hash-chained audit log (.audit.jsonl), when written.</summary>
    public string? AuditLogPath { get; set; }

    /// <summary>True when the forensic evidence payload was embedded in the output container.</summary>
    public bool? EvidenceEmbeddedInOutput { get; set; }

    // Measurements
    public AnalysisSnapshot? Before { get; set; }
    public AnalysisSnapshot? After { get; set; }

    /// <summary>Authenticity findings on the input (container, splice, ENF).</summary>
    public AuthenticityReport? Authenticity { get; set; }

    /// <summary>Statistics of the removed signal (input − output), when computed.</summary>
    public Analysis.ResidualAnalysis.ResidualStats? Residual { get; set; }

    /// <summary>Path of the residual-audition WAV, when <see cref="RestorationOptions.WriteResidualBus"/> was set.</summary>
    public string? ResidualPath { get; set; }

    /// <summary>Path of the per-frame residual energy CSV (confidence overlay data).</summary>
    public string? ResidualEnergyPath { get; set; }

    /// <summary>STOI(input → output): intelligibility preservation, 0..1, when computed.</summary>
    public double? StoiInputToOutput { get; set; }

    /// <summary>Path of the acoustic event index JSON, when built.</summary>
    public string? EventIndexPath { get; set; }

    /// <summary>Path of the CSV companion to the event index, when built.</summary>
    public string? EventIndexCsvPath { get; set; }

    /// <summary>Event counts by type (transient/tonal/speech/silence), for dossier display.</summary>
    public Dictionary<string, int>? EventCountsByType { get; set; }

    /// <summary>Path of the speaker voiceprint index JSON, when built.</summary>
    public string? SpeakerIndexPath { get; set; }

    /// <summary>PNG spectrogram of the decoded input (excluded from JSON).</summary>
    [JsonIgnore] public byte[]? SpectrogramBeforePng { get; set; }

    /// <summary>PNG spectrogram of the final output (excluded from JSON).</summary>
    [JsonIgnore] public byte[]? SpectrogramAfterPng { get; set; }

    // Chain
    public List<ProcessRecord> Chain { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public void SaveTo(string path) => System.IO.File.WriteAllText(path, ToJson());
}

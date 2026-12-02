using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ClarityForge.Processing;

/// <summary>One hypothesis branch: a name plus its restoration options.</summary>
public sealed record HypothesisBranch(string Name, RestorationOptions Options);

/// <summary>Per-branch outcome inside a hypothesis run.</summary>
public sealed class HypothesisResult
{
    public required string Name { get; init; }
    public string? OutputPath { get; init; }
    public bool Success { get; init; }
    public string? Error { get; init; }
    public ForensicReport? Report { get; init; }

    // Derived comparison metrics (null when unavailable).
    public double? LoudnessDeltaLufs { get; init; }
    public double? NoiseFloorDeltaDb { get; init; }
    public double? HumConfidenceAfter { get; init; }
    public long? ClippedAfter { get; init; }
    public int ProcessCount { get; init; }
    public int WarningCount { get; init; }
    public double? StoiInputToOutput { get; init; }
    public double? ResidualRemovedDb { get; init; }
    public double? ResidualSpeechBandFraction { get; init; }
    public int AuthenticityFindings { get; init; }
}

/// <summary>Full A/B/C… comparison across hypothesis branches.</summary>
public sealed class HypothesisReport
{
    public required string InputPath { get; init; }
    public required string InputSha256 { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public List<HypothesisResult> Branches { get; init; } = new();

    public string ToJson() => JsonSerializer.Serialize(this,
        new JsonSerializerOptions { WriteIndented = true });
}

/// <summary>
/// Multi-pass "hypothesis" forking: runs the same input through several
/// alternative restoration chains in parallel and produces a side-by-side
/// comparison of objective metrics — the analyst workflow equivalent of
/// CEDAR's manual A/B listening, but quantitative and reproducible.
/// </summary>
public sealed class HypothesisRunner
{
    /// <summary>
    /// Runs every branch against <paramref name="inputPath"/>, writing each
    /// output (plus forensic report and optional dossier) under
    /// <paramref name="outputDir"/> as <c>&lt;name&gt;&lt;ext&gt;</c>, and a
    /// <c>comparison.json</c> summarising all branches.
    /// </summary>
    public async Task<HypothesisReport> RunAsync(
        string inputPath, string outputDir,
        IReadOnlyList<HypothesisBranch> branches,
        bool writeDossiers = true,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (branches.Count == 0)
            throw new ArgumentException("At least one hypothesis branch is required.", nameof(branches));
        Directory.CreateDirectory(outputDir);

        // Decode once for the shared input hash? Each pipeline run re-decodes
        // and re-hashes — acceptable and keeps branches fully independent
        // (a crash in one branch cannot corrupt another's provenance).
        var results = new HypothesisResult?[branches.Count];

        await Parallel.ForEachAsync(
            Enumerable.Range(0, branches.Count),
            new ParallelOptions { CancellationToken = cancellationToken },
            async (i, ct) =>
            {
                var branch = branches[i];
                string safeName = string.Concat(branch.Name.Select(
                    ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_'));
                string ext = branches[i].Options.OutputExtension;
                string output = Path.Combine(outputDir, safeName + ext);
                string reportPath = Path.ChangeExtension(output, null) + ".forensic.json";

                progress?.Report(new PipelineProgress(PipelineStage.Processing,
                    $"Hypothesis '{branch.Name}'", (double)i / branches.Count));

                try
                {
                    var report = await new RestorationPipeline(branch.Options)
                        .RunAsync(inputPath, output, progress, ct);
                    report.SaveTo(reportPath);
                    if (writeDossiers)
                        ForensicDossier.Write(report,
                            Path.ChangeExtension(reportPath, ".dossier.html"));
                    results[i] = Summarize(branch.Name, output, report);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results[i] = new HypothesisResult
                    {
                        Name = branch.Name, OutputPath = output,
                        Success = false, Error = ex.Message,
                    };
                }
            });

        var report0 = results.FirstOrDefault(r => r?.Report is not null)?.Report;
        var hypothesis = new HypothesisReport
        {
            InputPath = Path.GetFullPath(inputPath),
            InputSha256 = report0?.InputSha256 ?? "",
            Branches = results.Select(r => r!).ToList(),
        };

        string cmpPath = Path.Combine(outputDir, "comparison.json");
        await File.WriteAllTextAsync(cmpPath, hypothesis.ToJson(), cancellationToken);
        return hypothesis;
    }

    private static HypothesisResult Summarize(string name, string output, ForensicReport r) => new()
    {
        Name = name,
        OutputPath = output,
        Success = true,
        Report = r,
        LoudnessDeltaLufs = r.Before?.IntegratedLufs is { } b && r.After?.IntegratedLufs is { } a
            ? a - b : null,
        NoiseFloorDeltaDb = r.Before?.NoiseFloorDb is { } nb && r.After?.NoiseFloorDb is { } na
            ? na - nb : null,
        HumConfidenceAfter = r.After?.HumConfidence,
        ClippedAfter = r.After?.ClippedSamples,
        ProcessCount = r.Chain.Count,
        WarningCount = r.Warnings.Count,
        StoiInputToOutput = r.StoiInputToOutput,
        ResidualRemovedDb = r.Residual?.RemovedEnergyDb,
        ResidualSpeechBandFraction = r.Residual?.SpeechBandFraction,
        AuthenticityFindings = CountFindings(r.Authenticity),
    };

    private static int CountFindings(AuthenticityReport? a)
    {
        if (a is null) return 0;
        return a.ContainerObservations.Count
            + a.Mp3Anomalies.Count
            + (a.SpliceCandidateCount ?? 0)
            + (a.EnfSpliceSuspects ?? 0);
    }
}

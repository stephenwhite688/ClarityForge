using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AudioForge.IO.Codecs;

namespace ClarityForge.Processing;

/// <summary>Result of processing one file in a batch.</summary>
public sealed record BatchItemResult(
    string InputPath,
    string? OutputPath,
    bool Success,
    string? Error,
    ForensicReport? Report);

/// <summary>Summary of a batch run.</summary>
public sealed class BatchSummary
{
    public int TotalFiles { get; set; }
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    public List<BatchItemResult> Items { get; set; } = new();

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
}

/// <summary>
/// Processes every supported audio file under a directory through the
/// same restoration chain, writing a forensic report JSON alongside each
/// output. Failures are collected, never fatal to the batch.
/// </summary>
public sealed class BatchRunner
{
    private static readonly HashSet<string> AudioExtensions = CodecManager.GetAllCodecs()
        .Where(c => c.CanRead)
        .SelectMany(c => c.SupportedExtensions)
        .Select(e => e.ToLowerInvariant())
        .ToHashSet();

    /// <summary>
    /// Runs the batch.
    /// </summary>
    /// <param name="inputDir">Directory to scan (recursive).</param>
    /// <param name="outputDir">Directory for processed files (mirrors input structure).</param>
    /// <param name="options">Restoration chain.</param>
    /// <param name="searchPattern">File pattern (default "*").</param>
    /// <param name="reportSuffix">Suffix for report files (default ".forensic.json").</param>
    /// <param name="writeDossiers">Also write a self-contained HTML forensic dossier per file (default true).</param>
    public async Task<BatchSummary> RunAsync(
        string inputDir, string outputDir, RestorationOptions options,
        string searchPattern = "*",
        string reportSuffix = ".forensic.json",
        bool writeDossiers = true,
        IProgress<PipelineProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(inputDir))
            throw new DirectoryNotFoundException($"Input directory not found: {inputDir}");

        var files = Directory.EnumerateFiles(inputDir, searchPattern, SearchOption.AllDirectories)
            .Where(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => f)
            .ToList();

        var pipeline = new RestorationPipeline(options);
        var summary = new BatchSummary { TotalFiles = files.Count };

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string input = files[i];
            string relative = Path.GetRelativePath(inputDir, input);
            string outName = Path.GetFileNameWithoutExtension(relative)
                + options.OutputExtension;
            string output = Path.Combine(outputDir, Path.GetDirectoryName(relative) ?? "", outName);

            progress?.Report(new PipelineProgress(PipelineStage.Processing,
                $"Batch {i + 1}/{files.Count}: {Path.GetFileName(input)}", (double)i / files.Count));

            try
            {
                var report = await pipeline.RunAsync(input, output, progress, cancellationToken);
                string reportPath = Path.ChangeExtension(output, null) + reportSuffix;
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
                report.SaveTo(reportPath);
                if (writeDossiers)
                {
                    string dossierPath = Path.ChangeExtension(reportPath, ".dossier.html");
                    ForensicDossier.Write(report, dossierPath);
                }
                summary.Succeeded++;
                summary.Items.Add(new BatchItemResult(input, output, true, null, report));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                summary.Failed++;
                summary.Items.Add(new BatchItemResult(input, null, false, ex.Message, null));
            }
        }

        return summary;
    }
}

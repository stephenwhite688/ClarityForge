using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using LLama;
using LLama.Common;
using LLama.Sampling;

namespace ClarityForge.Processing.LLM;

/// <summary>
/// Local LLM copilot via LLamaSharp (llama.cpp) — fully offline.
/// Qwen2.5-1.5B-Instruct Q4_K_M GGUF (~1.04 GB) downloads on demand
/// into the shared models dir; CF_LLM_MODEL env override supported.
///
/// This is a TIER-2 ASSISTIVE feature only: it answers questions and
/// drafts text for the examiner. It never touches audio, never feeds
/// the restoration pipeline, and its output must always be labelled
/// AI-generated — it is not evidence. Every call is audit-logged by
/// the caller (prompt + model name).
/// </summary>
public sealed class CopilotService : IDisposable
{
    private const string ModelFile = "qwen2.5-1.5b-instruct-q4_k_m.gguf";
    private const long ExpectedSize = 1_117_320_736;
    private const string BaseUrl =
        "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/";

    /// <summary>System prompt enforcing the assistive/non-evidence fence.</summary>
    public const string SystemPrompt =
        "You are ClarityForge's local assistive copilot for a forensic " +
        "audio workstation. You help the examiner think — summarising " +
        "transcripts, answering questions about the case material, and " +
        "drafting report notes. Rules: you NEVER modify or analyse raw " +
        "audio yourself; you NEVER present your output as fact or " +
        "evidence; you say 'assistive note' when you speculate; be " +
        "concise and technical; if you don't know, say so.";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private LLamaWeights? _weights;
    private StatelessExecutor? _executor;
    private readonly string _modelPath;

    public string ModelName { get; }

    private CopilotService(string modelPath)
    {
        _modelPath = modelPath;
        ModelName = Path.GetFileName(modelPath);
    }

    /// <summary>Resolves or downloads the LLM model. Returns path.</summary>
    public static async Task<string> EnsureModelAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var env = Environment.GetEnvironmentVariable("CF_LLM_MODEL");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var dir = TranscriptService.ModelDir;
        var dest = Path.Combine(dir, ModelFile);
        if (File.Exists(dest) && new FileInfo(dest).Length == ExpectedSize)
            return dest;

        Directory.CreateDirectory(dir);
        progress?.Report($"Downloading local LLM ({ExpectedSize / 1e9:F2} GB) — first use only…");
        var tmp = dest + ".part";
        await using (var net = await Http.GetStreamAsync(BaseUrl + ModelFile, ct).ConfigureAwait(false))
        await using (var file = File.Create(tmp))
        {
            var buf = new byte[1 << 20];
            long total = 0;
            int r;
            var lastPct = -1;
            while ((r = await net.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buf.AsMemory(0, r), ct).ConfigureAwait(false);
                total += r;
                int pct = (int)(total * 100 / ExpectedSize);
                if (pct != lastPct && pct % 10 == 0)
                {
                    lastPct = pct;
                    progress?.Report($"Downloading LLM… {pct}%");
                }
            }
        }
        var len = new FileInfo(tmp).Length;
        if (len != ExpectedSize)
        {
            File.Delete(tmp);
            throw new InvalidDataException(
                $"Model download size mismatch for {ModelFile} (got {len} expected {ExpectedSize})");
        }
        File.Move(tmp, dest, overwrite: true);
        return dest;
    }

    /// <summary>Gets the shared copilot instance, loading weights on first use.</summary>
    public static async Task<CopilotService> GetAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = await EnsureModelAsync(progress, ct).ConfigureAwait(false);
            var svc = new CopilotService(path);
            await svc.LoadAsync(progress, ct).ConfigureAwait(false);
            return svc;
        }
        finally { Gate.Release(); }
    }

    private async Task LoadAsync(IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report($"Loading {ModelName} into memory (~1 GB)…");
        var modelParams = new ModelParams(_modelPath) { ContextSize = 8192 };
        _weights = await LLamaWeights.LoadFromFileAsync(modelParams, ct)
            .ConfigureAwait(false);
        _executor = new StatelessExecutor(_weights, modelParams)
        {
            SystemMessage = SystemPrompt,
            ApplyTemplate = true,
        };
    }

    /// <summary>Streams a chat response for a user prompt. Yields text
    /// tokens; the caller assembles them. Thread-safe via Gate.</summary>
    public async IAsyncEnumerable<string> ChatAsync(string userPrompt,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await foreach (var token in _executor!.InferAsync(userPrompt,
                new InferenceParams
                {
                    MaxTokens = 1024,
                    SamplingPipeline = new DefaultSamplingPipeline
                    {
                        Temperature = 0.3f,
                        TopP = 0.9f,
                    },
                }, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                yield return token;
            }
        }
        finally { Gate.Release(); }
    }

    public void Dispose()
    {
        // StatelessExecutor holds an LLamaContext — release it, then weights
        (_executor as IDisposable)?.Dispose();
        _weights?.Dispose();
    }
}

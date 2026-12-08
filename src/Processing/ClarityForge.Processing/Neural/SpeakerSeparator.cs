using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClarityForge.Processing.Neural;

/// <summary>
/// MossFormer2_SS two-speaker separation (ClearerVoice-Studio,
/// Alibaba — Apache-2.0) via ONNX Runtime — 16 kHz mono in,
/// two stems out. ~228 MB FP32 model downloaded on demand.
///
/// Input: mono waveform float32 @16 kHz in [-1,1], arbitrary length.
/// Output: two separated source streams, same length (edge-trimmed).
/// Internally chunked (4 s windows, 0.25 s crossfade) so memory and
/// attention cost stay bounded on long exhibits.
///
/// Model: iazShadow/mossformer2-ss-16k-onnx — verified ONNX conversion
/// of alibabasglab/MossFormer2_SS_16K (max diff &lt;2.3e-3 vs PyTorch).
/// Trained on real meetings — better matched to forensic overlap
/// than clean-read corpora, but still English-centric.
/// </summary>
public sealed class SpeakerSeparator : IDisposable
{
    private const int SampleRate = 16000;
    private const string ModelFile = "mossformer2_ss_16k.onnx";
    private const long ExpectedSize = 228_294_331;
    private const string BaseUrl =
        "https://huggingface.co/iazShadow/mossformer2-ss-16k-onnx/resolve/main/";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string _outputName;

    public string ModelPath { get; }

    private SpeakerSeparator(string modelPath)
    {
        ModelPath = modelPath;
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
        };
        _session = new InferenceSession(modelPath, options);
        _inputName = _session.InputMetadata.ContainsKey("mix") ? "mix"
            : _session.InputMetadata.Keys.First();
        _outputName = _session.OutputMetadata.ContainsKey("sources") ? "sources"
            : _session.OutputMetadata.Keys.First();
    }

    /// <summary>Resolves or downloads the separation model. Returns path.</summary>
    public static async Task<string> EnsureModelAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var env = Environment.GetEnvironmentVariable("CF_SPKSEP_MODEL");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var dir = TranscriptService.ModelDir;
        var dest = Path.Combine(dir, ModelFile);
        if (File.Exists(dest) && new FileInfo(dest).Length == ExpectedSize)
            return dest;
        // a stale/broken convtasnet download from earlier builds must not
        // satisfy the size check for this model — filename differs anyway

        Directory.CreateDirectory(dir);
        progress?.Report($"Downloading MossFormer2 speaker separation model ({ExpectedSize / 1e6:F1} MB)…");
        var tmp = dest + ".part";
        await using (var net = await Http.GetStreamAsync(BaseUrl + ModelFile, ct).ConfigureAwait(false))
        await using (var file = File.Create(tmp))
        {
            await net.CopyToAsync(file, ct).ConfigureAwait(false);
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

    /// <summary>Creates a separator, downloading the model if needed.</summary>
    public static SpeakerSeparator Create(IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var path = EnsureModelAsync(progress, ct).GetAwaiter().GetResult();
        return new SpeakerSeparator(path);
    }

    /// <summary>Separates a mono 16 kHz waveform into two stems.</summary>
    /// Returns [stem0, stem1], each exactly input length.</summary>
    public (float[] Stem0, float[] Stem1) Separate(float[] mono16k,
        int chunkSamples = SampleRate * 4, int overlapSamples = SampleRate / 4)
    {
        int n = mono16k.Length;
        var acc0 = new double[n];
        var acc1 = new double[n];
        var wsum = new double[n];

        int hop = Math.Max(1, chunkSamples - overlapSamples);
        for (int start = 0; start < n; start += hop)
        {
            int len = Math.Min(chunkSamples, n - start);
            // reflect-pad short tails to a minimum workable chunk
            int pad = Math.Max(0, chunkSamples - len);
            var chunk = new float[len + pad];
            Array.Copy(mono16k, start, chunk, 0, len);
            if (pad > 0) Array.Copy(chunk, len - 1, chunk, len, pad); // hold last sample
            // model reshape requires encoder frames % 256 == 0; with the
            // encoder's (T/8 − 1) framing that means T % 2048 == 8
            int rem = (chunk.Length - 8) % 2048;
            if (rem != 0)
            {
                int add = 2048 - rem;
                Array.Resize(ref chunk, chunk.Length + add);
                for (int i = chunk.Length - add; i < chunk.Length; i++)
                    chunk[i] = chunk[Math.Min(i - add, len - 1)];
            }

            var input = new DenseTensor<float>(chunk, new[] { 1, chunk.Length });
            using var results = _session.Run(new[]
            {
                NamedOnnxValue.CreateFromTensor(_inputName, input),
            });
            var outTensor = (DenseTensor<float>)results.First(r => r.Name == _outputName)
                .AsTensor<float>();

            // output shape (1, 2, T') contiguous [stem][time]
            int t = outTensor.Dimensions[2];
            var span = outTensor.Buffer.Span;
            int take = Math.Min(t, len);
            for (int i = 0; i < take; i++)
            {
                // linear crossfade weight over the chunk
                double w = 1.0;
                int edge = overlapSamples / 2;
                if (i < edge) w = (i + 1) / (double)(edge + 1);
                else if (i >= len - edge) w = Math.Max(0, (len - i) / (double)(edge + 1));
                int idx = start + i;
                acc0[idx] += span[i] * w;
                acc1[idx] += span[t + i] * w;
                wsum[idx] += w;
            }
            if (start + len >= n) break;
        }

        var s0 = new float[n];
        var s1 = new float[n];
        for (int i = 0; i < n; i++)
        {
            double w = wsum[i] > 1e-6 ? wsum[i] : 1.0;
            s0[i] = (float)(acc0[i] / w);
            s1[i] = (float)(acc1[i] / w);
        }

        // The model's outputs are NOT normalised (per model card) — they
        // come back ~50x hot. Restore mixture level: gain = rms(mix) /
        // rms(stem0+stem1), applied equally to both stems so their
        // relative balance is preserved.
        double mixE = 0, sepE = 0;
        for (int i = 0; i < n; i++)
        {
            mixE += (double)mono16k[i] * mono16k[i];
            double sum = s0[i] + s1[i];
            sepE += sum * sum;
        }
        if (sepE > 1e-9 && mixE > 1e-9)
        {
            float g = (float)Math.Sqrt(mixE / sepE);
            for (int i = 0; i < n; i++) { s0[i] *= g; s1[i] *= g; }
        }
        return (s0, s1);
    }

    public void Dispose() => _session.Dispose();
}

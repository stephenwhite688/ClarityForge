using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ClarityForge.Processing.Neural;

/// <summary>
/// DPDFNet neural speech enhancement (Ceva-IP, Apache-2.0) via ONNX
/// Runtime. Streaming 48 kHz model: Vorbis-window STFT (960/480) →
/// [481×2] interleaved spec + GRU state → enhanced spec → OLA iSTFT.
/// Model downloads on demand to %LOCALAPPDATA%\ClarityForge\models\dpdfnet.
/// </summary>
public sealed class DpdfNetEnhancer : IDisposable
{
    public const int SampleRate = 48000;
    public const int Window = 960;
    public const int Hop = 480;
    public const int Bins = Window / 2 + 1;      // 481
    public const int SpecLen = Bins * 2;         // 962 interleaved re/im

    public enum ModelKind { DpdfNet8, DpdfNet2 }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly InferenceSession _session;
    private readonly Dsp _dsp = new();
    private readonly string _specInput, _stateInput, _specOutput, _stateOutput;
    private float[] _state;
    private float[] _initialState = Array.Empty<float>();
    private readonly float[] _spec = new float[SpecLen];
    private readonly float[] _specOut = new float[SpecLen];
    private readonly float[] _hop = new float[Hop];

    public string ModelPath { get; }

    private DpdfNetEnhancer(string modelPath)
    {
        ModelPath = modelPath;
        var options = new SessionOptions
        {
            IntraOpNumThreads = Environment.ProcessorCount,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
        };
        _session = new InferenceSession(modelPath, options);
        if (_session.InputMetadata.Count < 2 || _session.OutputMetadata.Count < 2)
            throw new InvalidOperationException("DPDFNet model must expose spec/state inputs and outputs.");
        _specInput = _session.InputMetadata.Keys.ElementAt(0);
        _stateInput = _session.InputMetadata.Keys.ElementAt(1);
        _specOutput = _session.OutputMetadata.Keys.ElementAt(0);
        _stateOutput = _session.OutputMetadata.Keys.ElementAt(1);
        _state = InitState(_session);
        _initialState = (float[])_state.Clone();
    }

    public static string ModelDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ClarityForge", "models", "dpdfnet");

    public static string ModelFileName(ModelKind kind) => kind switch
    {
        ModelKind.DpdfNet8 => "dpdfnet8_48khz_hr.onnx",
        _ => "dpdfnet2_48khz_hr.onnx",
    };

    private static readonly (string File, long Bytes)[] Catalog =
    {
        ("dpdfnet8_48khz_hr.onnx", 14_857_107),
        ("dpdfnet2_48khz_hr.onnx", 10_493_337),
    };

    private const string BaseUrl =
        "https://huggingface.co/Ceva-IP/DPDFNet/resolve/main/onnx/";

    /// <summary>Resolves or downloads the requested model. Returns path.</summary>
    public static async Task<string> EnsureModelAsync(ModelKind kind,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var env = Environment.GetEnvironmentVariable("CF_DPDFNET_MODEL");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var file = ModelFileName(kind);
        var dir = ModelDir;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, file);
        if (File.Exists(path)) return path;

        var expected = Catalog.First(c => c.File == file).Bytes;
        progress?.Report($"Downloading {file} ({expected / 1e6:F1} MB)…");
        var tmp = path + ".part";
        await using (var net = await Http.GetStreamAsync(BaseUrl + file, ct).ConfigureAwait(false))
        await using (var fs = File.Create(tmp))
            await net.CopyToAsync(fs, ct).ConfigureAwait(false);
        if (new FileInfo(tmp).Length != expected)
        {
            File.Delete(tmp);
            throw new InvalidOperationException(
                $"Model download size mismatch for {file} (got {new FileInfo(tmp).Length} expected {expected})");
        }
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    public static DpdfNetEnhancer Create(ModelKind kind = ModelKind.DpdfNet8,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var path = EnsureModelAsync(kind, progress, ct).GetAwaiter().GetResult();
        return new DpdfNetEnhancer(path);
    }

    /// <summary>Enhances a whole 48 kHz mono buffer. Output length equals
    /// input length (tail flushed with zeros).</summary>
    public float[] Enhance(float[] mono48k, CancellationToken ct = default)
    {
        Reset();
        int n = mono48k.Length;
        int hops = (n + Hop - 1) / Hop + 1;   // +1 flush hop for tail
        var output = new float[hops * Hop];
        for (int h = 0; h < hops; h++)
        {
            ct.ThrowIfCancellationRequested();
            int src = h * Hop;
            for (int i = 0; i < Hop; i++)
                _hop[i] = src + i < n ? mono48k[src + i] : 0f;
            ProcessHop(_hop, _hop);           // in-place ok? Analyze reads hop → synth writes hop
            Array.Copy(_hop, 0, output, h * Hop, Hop);
        }
        if (output.Length > n) Array.Resize(ref output, n);
        return output;
    }

    /// <summary>Diagnostics: RMS of last input/output spec magnitudes.</summary>
    public (double InRms, double OutRms, double StateMax) LastFrameStats { get; private set; }

    /// <summary>Processes one 480-sample hop in place.</summary>
    public void ProcessHop(ReadOnlySpan<float> input, Span<float> output)
    {
        _dsp.Analyze(input, _spec);
        var specTensor = new DenseTensor<float>(_spec, [1, 1, Bins, 2]);
        var stateTensor = new DenseTensor<float>(_state, [_state.Length]);
        var specValue = NamedOnnxValue.CreateFromTensor(_specInput, specTensor);
        var stateValue = NamedOnnxValue.CreateFromTensor(_stateInput, stateTensor);
        using var results = _session.Run([specValue, stateValue]);
        var specOut = results[0].AsEnumerable<float>().ToArray();
        var stateOut = results[1].AsEnumerable<float>().ToArray();
        specOut.CopyTo(_specOut, 0);
        stateOut.CopyTo(_state, 0);
        double inRms = 0, outRms = 0;
        for (int i = 0; i < SpecLen; i += 2)
        {
            inRms += _spec[i] * _spec[i] + _spec[i + 1] * _spec[i + 1];
            outRms += _specOut[i] * _specOut[i] + _specOut[i + 1] * _specOut[i + 1];
        }
        LastFrameStats = (Math.Sqrt(inRms / Bins), Math.Sqrt(outRms / Bins),
            _state.Max(Math.Abs));
        _dsp.Synthesize(_specOut, output);
    }

    /// <summary>Resets DSP buffers AND the GRU state — required between
    /// independent channels so state doesn't leak across them.</summary>
    public void Reset()
    {
        _dsp.Reset();
        Array.Copy(_initialState, _state, _state.Length);
    }
    public void Dispose() => _session.Dispose();

    private static float[] InitState(InferenceSession session)
    {
        var meta = session.ModelMetadata.CustomMetadataMap;
        int stateSize = 0;
        if (meta.TryGetValue("state_size", out var ss) &&
            int.TryParse(ss, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            stateSize = v;
        if (stateSize == 0)
        {
            // fall back to input shape: state tensor is 1-D
            foreach (var kv in session.InputMetadata)
                if (kv.Key.Contains("state", StringComparison.OrdinalIgnoreCase) &&
                    kv.Value.Dimensions.Length == 1)
                    stateSize = kv.Value.Dimensions[0];
        }
        if (stateSize == 0) throw new InvalidOperationException("Cannot determine DPDFNet state size.");

        var state = new float[stateSize];
        var erbInit = ParseList(meta.TryGetValue("erb_norm_init", out var ei) ? ei : "");
        var specInit = ParseList(meta.TryGetValue("spec_norm_init", out var si) ? si : "");
        int erbSize = meta.TryGetValue("erb_norm_state_size", out var es) &&
            int.TryParse(es, out var ev) ? ev : erbInit.Length;
        int specSize = meta.TryGetValue("spec_norm_state_size", out var ps) &&
            int.TryParse(ps, out var pv) ? pv : specInit.Length;
        Array.Copy(erbInit, 0, state, 0, Math.Min(erbSize, erbInit.Length));
        if (erbSize + specInit.Length <= stateSize)
            Array.Copy(specInit, 0, state, erbSize, Math.Min(specSize, specInit.Length));
        return state;
    }

    private static float[] ParseList(string value) =>
        string.IsNullOrWhiteSpace(value) ? Array.Empty<float>()
        : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
              .Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();

    /// <summary>Vorbis-window STFT (960/480) + OLA iSTFT — the DPDFNet
    /// DSP contract. Frequency bins stored [re,im] interleaved.</summary>
    private sealed class Dsp
    {
        private readonly float[] _window = new float[Window];
        private readonly float[] _inBuf = new float[Window];
        private readonly float[] _outBuf = new float[Window];
        private readonly float[] _re = new float[Window];
        private readonly float[] _im = new float[Window];
        private readonly BluesteinFft _fft = new(Window);

        public Dsp()
        {
            var half = Window / 2f;
            for (int i = 0; i < Window; i++)
            {
                var s = MathF.Sin(0.5f * MathF.PI * (i + 0.5f) / half);
                _window[i] = MathF.Sin(0.5f * MathF.PI * s * s);
            }
        }

        public void Reset()
        {
            Array.Clear(_inBuf); Array.Clear(_outBuf);
            Array.Clear(_re); Array.Clear(_im);
        }

        public void Analyze(ReadOnlySpan<float> hop, Span<float> spec)
        {
            Array.Copy(_inBuf, Hop, _inBuf, 0, Window - Hop);
            hop.CopyTo(_inBuf.AsSpan(Window - Hop));
            for (int i = 0; i < Window; i++) { _re[i] = _inBuf[i] * _window[i]; _im[i] = 0f; }
            _fft.Forward(_re, _im);
            for (int b = 0; b < Bins; b++)
            {
                spec[b * 2] = _re[b];
                spec[b * 2 + 1] = _im[b];
            }
        }

        public void Synthesize(ReadOnlySpan<float> spec, Span<float> hop)
        {
            Array.Clear(_re); Array.Clear(_im);
            for (int b = 0; b < Bins; b++)
            {
                _re[b] = spec[b * 2];
                _im[b] = spec[b * 2 + 1];
            }
            for (int b = 1; b < Window / 2; b++)
            {
                _re[Window - b] = _re[b];
                _im[Window - b] = -_im[b];
            }
            _fft.Inverse(_re, _im);
            Array.Copy(_outBuf, Hop, _outBuf, 0, Window - Hop);
            Array.Clear(_outBuf, Window - Hop, Hop);
            for (int i = 0; i < Window; i++) _outBuf[i] += _re[i] * _window[i];
            _outBuf.AsSpan(0, Hop).CopyTo(hop);
        }
    }
}

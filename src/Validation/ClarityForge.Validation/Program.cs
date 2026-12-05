using System.Text;
using System.Text.Json;
using AudioForge.IO;
using AudioForge.IO.Codecs;
using ClarityForge.Processing;
using ClarityForge.Processing.Processors;

// ClarityForge validation harness (spec v2 §3/§6): synthesises a speech-like
// reference with known ground truth, applies controlled degradations, runs
// the restoration pipeline, and scores STOI + segmental SNR before/after.
// Usage: ClarityForge.Validation [outDir]   (default: ./results)

string outDir = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "results");
Directory.CreateDirectory(outDir);
string workDir = Path.Combine(outDir, "work");
Directory.CreateDirectory(workDir);

const int Sr = 16000;
const double Seconds = 8.0;

var clean = SpeechLike.Generate(Sr, Seconds, seed: 1234);
await WriteWavAsync(Path.Combine(workDir, "clean.wav"), clean, Sr);

var scenarios = new List<Scenario>
{
    new("white-noise-10db",
        s => Degrade.AddNoise(s, Sr, snrDb: 10, seed: 7),
        o => { o.Dehiss = new DehissProcessor(); o.Dehum = new DehumProcessor(); o.Loudness = new LoudnessNormalizeProcessor(); },
        "dehiss+dehum+loudnorm"),
    new("hum-50hz",
        s => Degrade.AddHum(s, Sr, fundamental: 50, amp: 0.08),
        o => { o.Dehum = new DehumProcessor(); o.AdaptiveComb = new AdaptiveCombProcessor(); o.Loudness = new LoudnessNormalizeProcessor(); },
        "dehum+comb+loudnorm"),
    new("impulsive",
        s => Degrade.AddImpulsive(s, Sr, clicksPerSec: 3, thumps: 6, seed: 11),
        o => { o.Declick = new DeclickProcessor(); o.Dethump = new DethumpProcessor(); o.Loudness = new LoudnessNormalizeProcessor(); },
        "declick+dethump+loudnorm"),
    new("crackle",
        s => Degrade.AddCrackle(s, Sr, spikesPerSec: 150, seed: 5),
        o => { o.Decrackle = new DecrackleProcessor(); o.Loudness = new LoudnessNormalizeProcessor(); },
        "decrackle+loudnorm"),
    new("imp-declick-only",
        s => Degrade.AddImpulsive(s, Sr, clicksPerSec: 3, thumps: 6, seed: 11),
        o => { o.Declick = new DeclickProcessor(); },
        "declick"),
    new("imp-decrackle-only",
        s => Degrade.AddImpulsive(s, Sr, clicksPerSec: 3, thumps: 6, seed: 11),
        o => { o.Decrackle = new DecrackleProcessor(); },
        "decrackle"),
    new("imp-dethump-only",
        s => Degrade.AddImpulsive(s, Sr, clicksPerSec: 3, thumps: 6, seed: 11),
        o => { o.Dethump = new DethumpProcessor(); },
        "dethump"),
    new("imp-loudnorm-only",
        s => Degrade.AddImpulsive(s, Sr, clicksPerSec: 3, thumps: 6, seed: 11),
        o => { o.Loudness = new LoudnessNormalizeProcessor(); },
        "loudnorm"),
    new("band-limited",
        s => Degrade.BandLimit(s, Sr, lowHz: 300, highHz: 3400, noiseFloorDb: -45),
        o => { o.BandwidthExtension = new BandwidthExtensionProcessor(); o.Dehiss = new DehissProcessor(); o.Loudness = new LoudnessNormalizeProcessor(); },
        "bwext+dehiss+loudnorm"),
};

var rows = new List<Row>();
foreach (var sc in scenarios)
{
    Console.WriteLine($"--- {sc.Name} ---");
    string degPath = Path.Combine(workDir, $"{sc.Name}.wav");
    string outPath = Path.Combine(workDir, $"{sc.Name}.restored.wav");
    var degraded = sc.Degrade(clean);
    await WriteWavAsync(degPath, degraded, Sr);

    var options = new RestorationOptions
    {
        GenerateSpectrograms = false,
        WriteAuditTrail = false,
        RunAuthenticityChecks = false,
        EmbedEvidenceInOutput = false,
    };
    sc.Configure(options);

    var pipeline = new RestorationPipeline(options);
    var report = await pipeline.RunAsync(degPath, outPath);

    var restored = await ReadWavAsync(outPath);

    double stoiDeg = Stoi(degraded);
    double stoiRes = restored is null ? double.NaN : Stoi(restored);
    double snrDeg = SegSnr(clean, degraded);
    double snrRes = restored is null ? double.NaN : SegSnr(clean, restored);

    foreach (var rec in report.Chain)
    {
        var kv = string.Join(", ", rec.Stats.Select(kv2 => $"{kv2.Key}={kv2.Value}"));
        Console.WriteLine($"    [{rec.Id}] {kv}");
    }
    rows.Add(new Row(sc.Name, sc.Chain, stoiDeg, stoiRes, snrDeg, snrRes,
        report.Chain.Count(c => c.Stats.ContainsKey("error")),
        string.Join(";", report.Warnings.Take(2))));

    Console.WriteLine($"  STOI degraded={stoiDeg:F3} restored={stoiRes:F3} | " +
                      $"segSNR degraded={snrDeg:F1}dB restored={snrRes:F1}dB");
}

// ---------- report ----------
var md = new StringBuilder();
md.AppendLine("# ClarityForge validation report");
md.AppendLine();
md.AppendLine($"Generated {DateTime.Now:yyyy-MM-dd HH:mm} — speech-like reference, {Seconds:F0}s @ {Sr} Hz mono.");
md.AppendLine();
md.AppendLine("| Scenario | Chain | STOI in | STOI out | ΔSTOI | segSNR in | segSNR out | ΔSNR |");
md.AppendLine("|---|---|---|---|---|---|---|---|");
foreach (var r in rows)
{
    md.AppendLine($"| {r.Name} | {r.Chain} | {r.StoiIn:F3} | {r.StoiOut:F3} | {r.StoiOut - r.StoiIn:+0.000;-0.000} | " +
                  $"{r.SnrIn:F1} | {r.SnrOut:F1} | {r.SnrOut - r.SnrIn:+0.0;-0.0} dB |");
}
md.AppendLine();
md.AppendLine("STOI: higher is better (1.0 = identical to clean reference). segSNR: segmental SNR vs clean, dB.");
File.WriteAllText(Path.Combine(outDir, "validation-report.md"), md.ToString());
File.WriteAllText(Path.Combine(outDir, "validation-report.json"),
    JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"\nReport: {Path.Combine(outDir, "validation-report.md")}");

// ---------- helpers ----------
double Stoi(float[] test)
    => ClarityForge.Processing.Analysis.StoiMetric.Compute(clean, test, Sr, 1);

static double SegSnr(float[] reference, float[] test)
{
    // Gain-align first: restoration chains include loudness normalisation,
    // so a bare (r - t) error would measure the gain change, not the damage.
    double num = 0, den = 0;
    int n = Math.Min(reference.Length, test.Length);
    for (int i = 0; i < n; i++) { num += (double)reference[i] * test[i]; den += (double)test[i] * test[i]; }
    double g = den > 1e-12 ? num / den : 1.0;

    int frame = Sr / 40, hop = Sr / 100; // 25 ms / 10 ms
    double sum = 0; int cnt = 0;
    for (int s = 0; s + frame <= n; s += hop)
    {
        double sig = 0, err = 0;
        for (int i = 0; i < frame; i++)
        {
            double r = reference[s + i], t = test[s + i] * g;
            sig += r * r; err += (r - t) * (r - t);
        }
        if (sig < 1e-6) continue; // skip silence
        double snr = 10 * Math.Log10(sig / (err + 1e-12));
        sum += Math.Clamp(snr, -10, 50); cnt++;
    }
    return cnt > 0 ? sum / cnt : double.NaN;
}

static async Task WriteWavAsync(string path, float[] samples, int sr)
{
    long cursor = 0; long total = samples.Length;
    var stream = AudioStream.CreateStreaming(sr, 1, total, (dest, count) =>
    {
        long remaining = total - cursor;
        int frames = (int)Math.Min(count, remaining);
        if (frames <= 0) return 0;
        Array.Copy(samples, cursor, dest, 0, frames);
        cursor += frames;
        return frames;
    });
    await new WavCodec().WriteAsync(path, stream, null, 32, false, DitherMode.Tpdf, CancellationToken.None);
}

static async Task<float[]?> ReadWavAsync(string path)
{
    using var stream = await CodecManager.ReadAsync(path, CancellationToken.None);
    var buf = new float[(int)(stream.TotalFrames * stream.Channels)];
    int filled = 0;
    var scratch = new float[1 << 18];
    while (filled < buf.Length)
    {
        int frames = stream.ReadFramesInto(scratch,
            Math.Min(scratch.Length / stream.Channels, (buf.Length - filled) / stream.Channels));
        if (frames <= 0) break;
        Array.Copy(scratch, 0, buf, filled, frames * stream.Channels);
        filled += frames * stream.Channels;
    }
    if (filled < buf.Length) Array.Resize(ref buf, filled);
    return buf;
}

sealed record Scenario(string Name, Func<float[], float[]> Degrade,
    Action<RestorationOptions> Configure, string Chain);
sealed record Row(string Name, string Chain, double StoiIn, double StoiOut,
    double SnrIn, double SnrOut, int Errors, string Warnings);

/// <summary>Speech-like reference: harmonic stack through a 3-formant
/// spectral envelope, syllabic gating, vibrato — enough structure for
/// STOI's temporal-envelope analysis to be meaningful.</summary>
static class SpeechLike
{
    public static float[] Generate(int sr, double seconds, int seed)
    {
        int n = (int)(sr * seconds);
        var rng = new Random(seed);
        var s = new float[n];

        // Syllable plan: ~5 Hz-ish syllable rate with pauses.
        double sylRate = 3.2 + rng.NextDouble() * 0.8;         // syllables/sec
        int sylLen = (int)(sr / sylRate);
        var phases = new double[n];
        double f0base = 115 + rng.NextDouble() * 25;

        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sr;
            // syllabic envelope: raised-cosine on/off per syllable slot
            int slot = (int)(t * sylRate);
            double slotPos = t * sylRate - slot;
            double env = slotPos < 0.75
                ? 0.5 - 0.5 * Math.Cos(2 * Math.PI * slotPos / 0.75)   // attack+body
                : 0.5 + 0.5 * Math.Cos(2 * Math.PI * (slotPos - 0.75) / 0.25); // decay
            if (rng.NextDouble() < 0.06) env *= 0.15;                    // occasional weak syllable

            // f0 with vibrato + slow drift
            double f0 = f0base * (1 + 0.03 * Math.Sin(2 * Math.PI * 4.7 * t)
                                + 0.02 * Math.Sin(2 * Math.PI * 0.4 * t + 1.3));
            phases[i] = 2 * Math.PI * f0 / sr;

            // harmonic sum weighted by formant envelope (F1 500 / F2 1500 / F3 2600)
            double acc = 0;
            for (int h = 1; h <= 30; h++)
            {
                double fh = h * f0;
                if (fh > 5000) break;
                double w = Math.Exp(-0.5 * Sq((fh - 500) / 90))
                         + 0.8 * Math.Exp(-0.5 * Sq((fh - 1500) / 130))
                         + 0.6 * Math.Exp(-0.5 * Sq((fh - 2600) / 180));
                w /= (1 + 0.06 * h); // spectral tilt
                acc += w * Math.Sin(phases[i] * h + h * 0.7);
            }
            s[i] = (float)(acc * env * 0.02);
        }

        // light noise floor so de-hiss has something plausible to grab
        for (int i = 0; i < n; i++)
            s[i] += (float)(rng.NextDouble() * 2 - 1) * 0.0008f;

        float peak = 0;
        foreach (var v in s) peak = Math.Max(peak, Math.Abs(v));
        float g = peak > 0 ? 0.6f / peak : 1f;
        for (int i = 0; i < n; i++) s[i] *= g;
        return s;

        static double Sq(double x) => x * x;
    }
}

/// <summary>Controlled degradations applied to the clean reference.</summary>
static class Degrade
{
    public static float[] AddNoise(float[] s, int sr, double snrDb, int seed)
    {
        var rng = new Random(seed);
        double sig = 0;
        foreach (var v in s) sig += v * v;
        double noiseRms = Math.Sqrt(sig / s.Length) / Math.Pow(10, snrDb / 20);
        var o = (float[])s.Clone();
        for (int i = 0; i < o.Length; i++)
        {
            // Box-Muller
            double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble();
            double g = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            o[i] += (float)(g * noiseRms * 0.7071);
        }
        return o;
    }

    public static float[] AddHum(float[] s, int sr, double fundamental, double amp)
    {
        var o = (float[])s.Clone();
        for (int i = 0; i < o.Length; i++)
        {
            double t = (double)i / sr;
            o[i] += (float)(amp * (Math.Sin(2 * Math.PI * fundamental * t)
                                + 0.5 * Math.Sin(2 * Math.PI * 2 * fundamental * t)
                                + 0.3 * Math.Sin(2 * Math.PI * 3 * fundamental * t)));
        }
        return o;
    }

    public static float[] AddImpulsive(float[] s, int sr, double clicksPerSec, int thumps, int seed)
    {
        var rng = new Random(seed);
        var o = (float[])s.Clone();
        // sparse clicks: ~0.4 ms broadband noise burst with fast decay —
        // the vinyl-crackle signature (broadband, not a sine ping)
        int clicks = (int)(s.Length / (double)sr * clicksPerSec);
        for (int c = 0; c < clicks; c++)
        {
            int pos = rng.Next(0, o.Length - sr / 100);
            int len = Math.Max(4, sr / 4000); // ~0.25 ms
            double amp = 0.6 + rng.NextDouble() * 0.4;
            for (int i = 0; i < len && pos + i < o.Length; i++)
            {
                double env = Math.Exp(-i / 1.5);
                o[pos + i] += (float)(amp * env * (rng.NextDouble() * 2 - 1));
            }
        }
        // low-frequency thumps: 70 Hz decaying sine
        for (int c = 0; c < thumps; c++)
        {
            int pos = rng.Next(sr, o.Length - sr);
            int len = sr / 5; // 200 ms
            for (int i = 0; i < len && pos + i < o.Length; i++)
                o[pos + i] += (float)(0.5 * Math.Exp(-i / (sr * 0.04))
                                    * Math.Sin(2 * Math.PI * 70 * i / sr));
        }
        return o;
    }

    /// <summary>Dense low-level crackle: many tiny 1–3 sample spikes per
    /// second — the ground-in vinyl/grit signature decrackle targets.</summary>
    public static float[] AddCrackle(float[] s, int sr, double spikesPerSec, int seed)
    {
        var rng = new Random(seed);
        var o = (float[])s.Clone();
        int spikes = (int)(s.Length / (double)sr * spikesPerSec);
        for (int c = 0; c < spikes; c++)
        {
            int pos = rng.Next(0, o.Length - 4);
            int len = 1 + rng.Next(3);
            double amp = 0.15 + rng.NextDouble() * 0.35;
            int sign = rng.Next(2) == 0 ? 1 : -1;
            for (int i = 0; i < len; i++)
                o[pos + i] += (float)(sign * amp * Math.Exp(-i / 1.2) * (0.6 + rng.NextDouble() * 0.4));
        }
        return o;
    }

    /// <summary>Telephone-band limitation via STFT brick-wall mask +
    /// in-band noise floor — deterministic stand-in for a band-limited
    /// capture.</summary>
    public static float[] BandLimit(float[] s, int sr, double lowHz, double highHz, double noiseFloorDb)
    {
        const int fftSize = 2048;
        var output = new float[s.Length];
        var mask = new BrickWallModifier(lowHz, highHz, sr, fftSize);
        AudioForge.DSP.Analysis.Stft.ProcessChannel(s, output, mask, sr, fftSize, 0,
            AudioForge.DSP.Analysis.WindowType.Hann);

        var o = output;
        var rng = new Random(99);
        double nf = Math.Pow(10, noiseFloorDb / 20) * 0.05;
        for (int i = 0; i < o.Length; i++) o[i] += (float)((rng.NextDouble() * 2 - 1) * nf);
        return o;
    }

    private sealed class BrickWallModifier : AudioForge.DSP.Analysis.ISpectralModifier
    {
        private readonly double _lo, _hi, _binHz;
        public BrickWallModifier(double lo, double hi, int sr, int fftSize)
        { _lo = lo; _hi = hi; _binHz = (double)sr / fftSize; }

        public void ProcessFrame(Span<float> re, Span<float> im, int channel, double timeSeconds)
        {
            for (int k = 0; k < re.Length; k++)
            {
                int kb = Math.Min(k, re.Length - k);
                double f = kb * _binHz;
                if (f < _lo || f > _hi) { re[k] = 0; im[k] = 0; }
            }
        }
    }
}

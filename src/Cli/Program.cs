using ClarityForge.Processing;
using ClarityForge.Processing.Processors;

// ClarityForge CLI — scripted access to the forensic restoration pipeline.
//
//   clarityforge restore <input> <output> [--chain a,b,c] [--no-auth] ...
//   clarityforge compare <input> <outdir> --a "declip,dehum" --b "declip,dehum,dehiss,dereverb"
//   clarityforge batch   <inputDir> <outDir> [same chain flags]
//
// Chain flags: declip declick decrackle dethump spectralrepair dehum dehiss dereverb comb
//              whisper bwext eqmatch loudness
// Extra flags (default on where sensible): auth residual stoi events audit
//              evidence dossier spectrograms

return await ClarityForge.Cli.Cli.RunAsync(args);

namespace ClarityForge.Cli
{
    internal static class Cli
    {
        private static readonly HashSet<string> ChainNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "declip", "declick", "decrackle", "dethump", "spectralrepair", "tonenotch", "dehum", "dehiss",
            "dereverb", "voiceiso", "neuralden", "comb", "whisper", "bwext", "eqmatch", "loudness", "ambi", "spksep",
        };

        private static readonly HashSet<string> ExtraNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "auth", "residual", "stoi", "events", "speakers", "audit", "evidence",
            "dossier", "spectrograms",
        };

        public static async Task<int> RunAsync(string[] args)
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                PrintUsage();
                return args.Length == 0 ? 1 : 0;
            }

            try
            {
                return args[0].ToLowerInvariant() switch
                {
                    "restore" => await RestoreAsync(args[1..]),
                    "compare" => await CompareAsync(args[1..]),
                    "batch" => await BatchAsync(args[1..]),
                    "index" => await IndexAsync(args[1..]),
                    "query" => await QueryAsync(args[1..]),
                    "cqt" => await CqtAsync(args[1..]),
                    "speakers" => await SpeakersAsync(args[1..]),
                    "match" => await MatchAsync(args[1..]),
                    _ => Unknown(args[0]),
                };
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"error: {ex.Message}");
                return 2;
            }
        }

        private static int Unknown(string cmd)
        {
            Console.Error.WriteLine($"unknown command '{cmd}'");
            PrintUsage();
            return 2;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("""
                ClarityForge — forensic audio restoration

                restore <input> <output> [flags]     run the pipeline on one file
                compare <input> <outdir> --a S --b S run hypothesis branches A/B
                batch   <inDir> <outDir> [flags]     process every supported file
                index   <input> [outPrefix]          build acoustic event index (JSON+CSV)
                query   <index.json> [filters]       search an event index
                cqt     <input> [seconds]            constant-Q tonal peak listing
                speakers <input>                    index speech segments as voiceprints
                match   <enrol.wav> <search.wav>    rank segments by speaker similarity

                --chain name,name,...   processors (default: declip,declick,dehum,loudness)
                --order id,id,...       execution order override (processor Ids)
                --set proc.Prop=value   override a processor parameter
                                       (repeatable; e.g. --set dehum.FundamentalHz=100)
                --stretch [rate]        WSOLA pitch-locked time stretch (default 0.8x)
                --case <id>             case identifier stamped into report/dossier/audit
                --examiner <name>       examiner name stamped into report/dossier/audit
                --no-<extra>            disable an extra output
                extras: auth residual stoi events speakers audit evidence dossier spectrograms
                """);
        }

        private static readonly Dictionary<string, string> ProcessorProps = new(StringComparer.OrdinalIgnoreCase)
        {
            ["declip"] = nameof(RestorationOptions.Declip),
            ["declick"] = nameof(RestorationOptions.Declick),
            ["decrackle"] = nameof(RestorationOptions.Decrackle),
            ["dethump"] = nameof(RestorationOptions.Dethump),
            ["spectralrepair"] = nameof(RestorationOptions.SpectralRepair),
            ["tonenotch"] = nameof(RestorationOptions.ToneNotch),
            ["dehum"] = nameof(RestorationOptions.Dehum),
            ["dehiss"] = nameof(RestorationOptions.Dehiss),
            ["dereverb"] = nameof(RestorationOptions.Dereverb),
            ["voiceiso"] = nameof(RestorationOptions.VoiceIsolation),
            ["neuralden"] = nameof(RestorationOptions.NeuralDenoise),
            ["comb"] = nameof(RestorationOptions.AdaptiveComb),
            ["whisper"] = nameof(RestorationOptions.WhisperBoost),
            ["bwext"] = nameof(RestorationOptions.BandwidthExtension),
            ["eqmatch"] = nameof(RestorationOptions.EqMatch),
            ["loudness"] = nameof(RestorationOptions.Loudness),
            ["ambi"] = nameof(RestorationOptions.Ambisonics),
            ["spksep"] = nameof(RestorationOptions.SpeakerSeparation),
        };

        /// <summary>Parses flags into a RestorationOptions.</summary>
        private static RestorationOptions ParseOptions(string[] flags, string? defaultChain = null)
        {
            var chain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sets = new List<string>();
            double? stretchRate = null;
            string? chainArg = defaultChain;
            string? orderArg = null;
            string? caseId = null;
            string? examiner = null;

            for (int i = 0; i < flags.Length; i++)
            {
                string f = flags[i];
                if (f == "--chain" && i + 1 < flags.Length) chainArg = flags[++i];
                else if (f == "--order" && i + 1 < flags.Length) orderArg = flags[++i];
                else if (f == "--set" && i + 1 < flags.Length) sets.Add(flags[++i]);
                else if (f == "--case" && i + 1 < flags.Length) caseId = flags[++i];
                else if (f == "--examiner" && i + 1 < flags.Length) examiner = flags[++i];
                else if (f == "--stretch")
                    stretchRate = i + 1 < flags.Length && !flags[i + 1].StartsWith("--")
                        ? double.Parse(flags[++i]) : 0.8;
                else if (f.StartsWith("--no-", StringComparison.Ordinal))
                    disabled.Add(f[5..]);
                else if (f.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"unknown flag '{f}'");
            }

            var names = (chainArg ?? "declip,declick,dehum,loudness")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var n in names)
            {
                if (!ChainNames.Contains(n))
                    throw new ArgumentException($"unknown processor '{n}'");
                chain.Add(n.ToLowerInvariant());
            }

            bool On(string key) => chain.Contains(key) && !disabled.Contains(key);
            bool Extra(string key) => !disabled.Contains(key);

            var o = new RestorationOptions
            {
                CaseId = caseId,
                Examiner = examiner,
                Declip = On("declip") ? new DeclipProcessor() : null,
                Declick = On("declick") ? new DeclickProcessor() : null,
                Decrackle = On("decrackle") ? new DecrackleProcessor() : null,
                Dethump = On("dethump") ? new DethumpProcessor() : null,
                SpectralRepair = On("spectralrepair") ? new SpectralRepairProcessor() : null,
                ToneNotch = On("tonenotch") ? new ToneNotchProcessor() : null,
                Dehum = On("dehum") ? new DehumProcessor() : null,
                Dehiss = On("dehiss") ? new DehissProcessor() : null,
                Dereverb = On("dereverb") ? new DereverbProcessor() : null,
                VoiceIsolation = On("voiceiso") ? new VoiceIsolationProcessor() : null,
                NeuralDenoise = On("neuralden") ? new NeuralDenoiseProcessor() : null,
                AdaptiveComb = On("comb") ? new AdaptiveCombProcessor() : null,
                WhisperBoost = On("whisper") ? new WhisperBoostProcessor() : null,
                BandwidthExtension = On("bwext") ? new BandwidthExtensionProcessor() : null,
                EqMatch = On("eqmatch") ? new EqMatchProcessor() : null,
                Loudness = On("loudness") ? new LoudnessNormalizeProcessor() : null,
                Ambisonics = On("ambi") ? new AmbisonicsProcessor() : null,
                SpeakerSeparation = On("spksep") ? new SpeakerSeparationProcessor() : null,
                RunAuthenticityChecks = Extra("auth"),
                WriteResidualBus = Extra("residual"),
                ComputeStoi = Extra("stoi"),
                BuildEventIndex = Extra("events"),
                BuildSpeakerIndex = Extra("speakers"),
                WriteAuditTrail = Extra("audit"),
                EmbedEvidenceInOutput = Extra("evidence"),
                GenerateSpectrograms = Extra("spectrograms"),
                TimeStretchRate = stretchRate,
                ChainOrder = orderArg?.Split(',', StringSplitOptions.RemoveEmptyEntries
                    | StringSplitOptions.TrimEntries)
                    .Select(s => s.ToLowerInvariant() switch
                    {
                        "comb" => "adaptivecomb", "whisper" => "whisperboost",
                        "bwext" => "bandwidthext", "loudness" => "loudnorm",
                        "neuralden" => "neuraldenoise", "ambi" => "ambisonics",
                        "spksep" => "speakersep", _ => s,
                    })
                    .ToArray(),
            };
            ApplySets(o, sets);
            return o;
        }

        /// <summary>Applies "proc.Prop=value" overrides via reflection.</summary>
        private static void ApplySets(RestorationOptions o, List<string> sets)
        {
            foreach (var s in sets)
            {
                int eq = s.IndexOf('=');
                int dot = s.IndexOf('.');
                if (eq <= 0 || dot <= 0 || dot > eq)
                    throw new ArgumentException($"bad --set '{s}' (want proc.Prop=value)");
                string procKey = s[..dot].Trim();
                string propName = s[(dot + 1)..eq].Trim();
                string valStr = s[(eq + 1)..].Trim();
                if (procKey.Equals("stretch", StringComparison.OrdinalIgnoreCase))
                {
                    if (!propName.Equals("Rate", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException($"unknown stretch property '{propName}'");
                    o.TimeStretchRate = double.Parse(valStr);
                    continue;
                }
                if (!ProcessorProps.TryGetValue(procKey, out var optProp))
                    throw new ArgumentException($"unknown processor '{procKey}' in --set");

                var proc = typeof(RestorationOptions).GetProperty(optProp)?.GetValue(o);
                if (proc is null)
                    throw new ArgumentException($"processor '{procKey}' is not enabled");
                var prop = proc.GetType().GetProperty(propName,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.IgnoreCase)
                    ?? throw new ArgumentException($"unknown property '{propName}' on {procKey}");
                object? val = prop.PropertyType == typeof(string)
                    ? valStr
                    : System.ComponentModel.TypeDescriptor.GetConverter(prop.PropertyType)
                        .ConvertFromString(valStr);
                prop.SetValue(proc, val);
            }
        }

        private static async Task<int> RestoreAsync(string[] args)
        {
            if (args.Length < 2) { PrintUsage(); return 1; }
            string input = args[0], output = args[1];
            var options = ParseOptions(args[2..]);

            var progress = new Progress<PipelineProgress>(p =>
                Console.Error.WriteLine($"[{p.Stage}] {p.Message}"));
            var report = await new RestorationPipeline(options)
                .RunAsync(input, output, progress, CancellationToken.None);

            string reportPath = Path.ChangeExtension(output, null) + ".forensic.json";
            report.SaveTo(reportPath);
            if (!args.Contains("--no-dossier"))
                ForensicDossier.Write(report, Path.ChangeExtension(reportPath, ".dossier.html"));

            Console.WriteLine($"output  {output}");
            Console.WriteLine($"report  {reportPath}");
            Console.WriteLine($"loudness {report.Before?.IntegratedLufs:F1} -> {report.After?.IntegratedLufs:F1} LUFS");
            return 0;
        }

        private static async Task<int> CompareAsync(string[] args)
        {
            if (args.Length < 3) { PrintUsage(); return 1; }
            string input = args[0], outDir = args[1];

            string? chainA = null, chainB = null;
            var rest = new List<string>();
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--a" && i + 1 < args.Length) chainA = args[++i];
                else if (args[i] == "--b" && i + 1 < args.Length) chainB = args[++i];
                else rest.Add(args[i]);
            }
            if (chainA is null || chainB is null)
                throw new ArgumentException("compare requires --a <chain> and --b <chain>");

            var branches = new[]
            {
                new HypothesisBranch("A_" + Sanitize(chainA), ParseOptions(rest.ToArray(), chainA)),
                new HypothesisBranch("B_" + Sanitize(chainB), ParseOptions(rest.ToArray(), chainB)),
            };

            var result = await new HypothesisRunner().RunAsync(
                input, outDir, branches, writeDossiers: true,
                progress: new Progress<PipelineProgress>(p =>
                    Console.Error.WriteLine($"[{p.Stage}] {p.Message}")),
                CancellationToken.None);

            Console.WriteLine($"comparison {Path.Combine(outDir, "comparison.json")}");
            foreach (var b in result.Branches)
                Console.WriteLine($"  {b.Name,-30} {(b.Success ? "ok" : "FAIL: " + b.Error)}");
            return result.Branches.All(b => b.Success) ? 0 : 1;
        }

        private static async Task<int> BatchAsync(string[] args)
        {
            if (args.Length < 2) { PrintUsage(); return 1; }
            string inDir = args[0], outDir = args[1];
            var options = ParseOptions(args[2..]);

            int ok = 0, fail = 0;
            foreach (var file in Directory.EnumerateFiles(inDir))
            {
                var codec = AudioForge.IO.Codecs.CodecManager.GetCodecForExtension(file);
                if (codec is null || !codec.CanRead) continue;
                string output = Path.Combine(outDir,
                    Path.GetFileNameWithoutExtension(file) + options.OutputExtension);
                try
                {
                    var report = await new RestorationPipeline(options)
                        .RunAsync(file, output, null, CancellationToken.None);
                    string reportPath = Path.ChangeExtension(output, null) + ".forensic.json";
                    report.SaveTo(reportPath);
                    ForensicDossier.Write(report, Path.ChangeExtension(reportPath, ".dossier.html"));
                    ok++;
                    Console.WriteLine($"ok   {Path.GetFileName(file)}");
                }
                catch (Exception ex)
                {
                    fail++;
                    Console.Error.WriteLine($"fail {Path.GetFileName(file)}: {ex.Message}");
                }
            }
            Console.WriteLine($"batch complete: {ok} ok, {fail} failed");
            return fail == 0 ? 0 : 1;
        }

        /// <summary>Decodes a file and writes .events.json + .events.csv.</summary>
        private static async Task<int> IndexAsync(string[] args)
        {
            if (args.Length < 1) { PrintUsage(); return 1; }
            string input = args[0];
            string prefix = args.Length > 1 ? args[1]
                : Path.ChangeExtension(input, null);

            var (samples, channels, sampleRate) = await ReadAllAsync(input);
            var index = AudioForge.Analysis.EventIndexer.Analyze(samples, channels, sampleRate);

            string jsonPath = prefix + ".events.json";
            string csvPath = prefix + ".events.csv";
            await File.WriteAllTextAsync(jsonPath,
                System.Text.Json.JsonSerializer.Serialize(index));
            await File.WriteAllTextAsync(csvPath, AudioForge.Analysis.EventIndexer.ToCsv(index));

            Console.WriteLine($"index  {jsonPath}");
            Console.WriteLine($"csv    {csvPath}");
            Console.WriteLine($"events {index.Events.Count} " +
                $"({string.Join(", ", index.CountsByType.Select(kv => $"{kv.Key}:{kv.Value}"))})");
            return 0;
        }

        /// <summary>Queries an .events.json index.</summary>
        private static async Task<int> QueryAsync(string[] args)
        {
            if (args.Length < 1) { PrintUsage(); return 1; }
            var index = System.Text.Json.JsonSerializer.Deserialize<AudioForge.Analysis.EventIndexer.EventIndex>(
                await File.ReadAllTextAsync(args[0]))
                ?? throw new InvalidDataException("empty or invalid index file");

            string? type = null; double? t0 = null, t1 = null, f0 = null, f1 = null;
            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                string val = i + 1 < args.Length ? args[++i] : "";
                switch (a)
                {
                    case "--type": type = val; break;
                    case "--from": t0 = double.Parse(val); break;
                    case "--to": t1 = double.Parse(val); break;
                    case "--freq": f0 = double.Parse(val); break;
                    case "--freq-max": f1 = double.Parse(val); break;
                    default: throw new ArgumentException($"unknown query flag '{a}'");
                }
            }

            var hits = AudioForge.Analysis.EventIndexer.Query(index,
                type: type, minTime: t0, maxTime: t1, minFreqHz: f0, maxFreqHz: f1);
            Console.WriteLine($"{hits.Count} event(s)");
            foreach (var e in hits.Take(200))
            {
                Console.WriteLine($"  {e.TimeSeconds,10:F3}s  {e.Type,-9}" +
                    (e.FrequencyHz is { } fq ? $"  {fq,8:F1} Hz" : "") +
                    (e.DurationSeconds is { } d ? $"  {d,6:F2}s" : "") +
                    $"  score {e.Score:F2}");
            }
            if (hits.Count > 200) Console.WriteLine($"  ... {hits.Count - 200} more");
            return 0;
        }

        /// <summary>Constant-Q tonal peak listing for a file segment.</summary>
        private static async Task<int> CqtAsync(string[] args)
        {
            if (args.Length < 1) { PrintUsage(); return 1; }
            string input = args[0];
            double seconds = args.Length > 1 ? double.Parse(args[1]) : 4.0;

            var (samples, channels, sampleRate) = await ReadAllAsync(input);
            // Mono downmix, capped at `seconds`.
            int frames = (int)Math.Min(samples.Length / channels, seconds * sampleRate);
            var mono = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                double s = 0;
                for (int c = 0; c < channels; c++) s += samples[i * channels + c];
                mono[i] = (float)(s / channels);
            }

            var peaks = AudioForge.DSP.Analysis.ConstantQ.Peaks(mono, sampleRate);
            Console.WriteLine($"{peaks.Length} CQT peak(s) above median+12dB ({seconds}s, {sampleRate}Hz):");
            foreach (var p in peaks.Take(40))
                Console.WriteLine($"  {p.FrequencyHz,10:F2} Hz   {p.MagnitudeDb,7:F1} dB");
            return 0;
        }

        /// <summary>Shared decode helper for index/cqt commands.</summary>
        private static async Task<(float[] samples, int channels, int sampleRate)> ReadAllAsync(string path)
        {
            using var stream = await AudioForge.IO.Codecs.CodecManager.ReadAsync(path, CancellationToken.None);
            int channels = stream.Channels, sampleRate = stream.SampleRate;
            long totalFrames = stream.TotalFrames;
            var buffer = new float[(int)(totalFrames * channels)];
            int filled = 0;
            var scratch = new float[1 << 18];
            while (filled < buffer.Length)
            {
                int frames = stream.ReadFramesInto(scratch,
                    Math.Min(scratch.Length / channels, (buffer.Length - filled) / channels));
                if (frames <= 0) break;
                Array.Copy(scratch, 0, buffer, filled, frames * channels);
                filled += frames * channels;
            }
            if (filled < buffer.Length) Array.Resize(ref buffer, filled);
            return (buffer, channels, sampleRate);
        }

        /// <summary>Indexes speech segments as voiceprints and lists them.</summary>
        private static async Task<int> SpeakersAsync(string[] args)
        {
            if (args.Length < 1) { PrintUsage(); return 1; }
            var (samples, channels, sampleRate) = await ReadAllAsync(args[0]);
            var segs = AudioForge.Analysis.SpeakerIndexer.Index(samples, channels, sampleRate);
            Console.WriteLine($"{segs.Count} speech segment(s) indexed:");
            foreach (var s in segs)
            {
                var p = s.Print;
                Console.WriteLine($"  #{s.SegmentIndex}  {p.StartSeconds,8:F2}s +{p.DurationSeconds,5:F2}s" +
                    $"  f0={p.MedianPitchHz,6:F1}Hz cv={p.PitchCv:F2} voiced={p.VoicedFraction:P0}" +
                    $"  centroid={p.SpectralCentroidHz,6:F0}Hz flat={p.SpectralFlatness:F2}");
            }
            var clusters = AudioForge.Analysis.SpeakerIndexer.Cluster(segs);
            Console.WriteLine($"{clusters.Count} probable speaker cluster(s):");
            foreach (var cl in clusters)
                Console.WriteLine($"  speaker {cl.Id}: {cl.Members.Count} segment(s), {cl.TotalDurationSeconds:F1}s total");
            return 0;
        }

        /// <summary>Ranks speech segments in a search file by similarity to an enrolment clip.</summary>
        private static async Task<int> MatchAsync(string[] args)
        {
            if (args.Length < 2) { PrintUsage(); return 1; }
            // Enrolment: use the whole file (or first 5 s) as the reference voice.
            var (es, ec, esr) = await ReadAllAsync(args[0]);
            int eFrames = Math.Min(es.Length / ec, 5 * esr);
            var enrolPrint = AudioForge.Analysis.SpeakerIndexer.ComputePrint(
                es, ec, esr, 0, (double)eFrames / esr);

            var (ss, sc, ssr) = await ReadAllAsync(args[1]);
            var index = AudioForge.Analysis.SpeakerIndexer.Index(ss, sc, ssr);
            var hits = AudioForge.Analysis.SpeakerIndexer.Match(enrolPrint, index, maxDistance: 0.6);
            Console.WriteLine($"enrolment f0={enrolPrint.MedianPitchHz:F1}Hz centroid={enrolPrint.SpectralCentroidHz:F0}Hz");
            Console.WriteLine($"{hits.Count} match(es) within distance 0.6:");
            foreach (var (seg, dist) in hits.Take(50))
            {
                var p = seg.Print;
                Console.WriteLine($"  {p.StartSeconds,8:F2}s +{p.DurationSeconds,5:F2}s  dist={dist:F3}" +
                    $"  f0={p.MedianPitchHz,6:F1}Hz centroid={p.SpectralCentroidHz,6:F0}Hz");
            }
            return 0;
        }

        private static string Sanitize(string s) =>
            string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
    }
}

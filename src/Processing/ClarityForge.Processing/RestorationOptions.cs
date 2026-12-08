using ClarityForge.Processing.Processors;

namespace ClarityForge.Processing;

/// <summary>
/// Configuration for a restoration run. Each processor property is null
/// when that process is disabled; set an options instance to enable it
/// with the given parameters.
/// </summary>
public sealed class RestorationOptions
{
    /// <summary>Case identifier stamped into the forensic report/dossier/audit (chain of custody).</summary>
    public string? CaseId { get; set; }

    /// <summary>Examiner name stamped into the forensic report/dossier/audit.</summary>
    public string? Examiner { get; set; }

    /// <summary>De-clip settings, or null to skip.</summary>
    public DeclipProcessor? Declip { get; set; }

    /// <summary>De-click settings, or null to skip.</summary>
    public DeclickProcessor? Declick { get; set; }

    /// <summary>De-crackle (dense low-level crackle) settings, or null to skip.</summary>
    public DecrackleProcessor? Decrackle { get; set; }

    /// <summary>De-thump (LF transient) settings, or null to skip.</summary>
    public DethumpProcessor? Dethump { get; set; }

    /// <summary>Spectral repair (dropout interpolation) settings, or null to skip.</summary>
    public SpectralRepairProcessor? SpectralRepair { get; set; }

    /// <summary>CQT-guided stationary tone-notch settings, or null to skip.</summary>
    public ToneNotchProcessor? ToneNotch { get; set; }

    /// <summary>De-hum settings, or null to skip.</summary>
    public DehumProcessor? Dehum { get; set; }

    /// <summary>Spectral-subtraction de-hiss settings, or null to skip (Phase 2).</summary>
    public DehissProcessor? Dehiss { get; set; }

    /// <summary>WPE dereverberation settings, or null to skip (Phase 3).</summary>
    public DereverbProcessor? Dereverb { get; set; }

    /// <summary>Adaptive comb hum/engine removal settings, or null to skip.</summary>
    public AdaptiveCombProcessor? AdaptiveComb { get; set; }

    /// <summary>Whisper-boost spectral expansion settings, or null to skip.</summary>
    public WhisperBoostProcessor? WhisperBoost { get; set; }

    /// <summary>Voice-isolation (dialogue enhancement) settings, or null to skip.</summary>
    public VoiceIsolationProcessor? VoiceIsolation { get; set; }

    /// <summary>Neural denoise (DPDFNet) settings, or null to skip.</summary>
    public NeuralDenoiseProcessor? NeuralDenoise { get; set; }

    /// <summary>Ambisonics (FOA) decoder settings, or null to skip.
    /// Requires 4-channel input.</summary>
    public AmbisonicsProcessor? Ambisonics { get; set; }

    /// <summary>Neural 2-speaker separation (Conv-TasNet) settings,
    /// or null to skip.</summary>
    public SpeakerSeparationProcessor? SpeakerSeparation { get; set; }

    /// <summary>
    /// Bandwidth-extension (spectral folding) settings for band-limited
    /// sources, or null to skip.
    /// </summary>
    public BandwidthExtensionProcessor? BandwidthExtension { get; set; }

    /// <summary>
    /// Spectral-match EQ settings (reference file + band parameters), or
    /// null to skip.
    /// </summary>
    public EqMatchProcessor? EqMatch { get; set; }

    /// <summary>Loudness normalisation settings, or null to skip.</summary>
    public LoudnessNormalizeProcessor? Loudness { get; set; }

    /// <summary>
    /// Optional processor execution order — a list of processor
    /// <see cref="IAudioProcessor.Id"/> values. When null/empty the
    /// default forensic order is used. Ids not present in the list run
    /// afterwards in default order; unknown ids are ignored.
    /// </summary>
    public IReadOnlyList<string>? ChainOrder { get; set; }

    /// <summary>Output file extension (default ".wav" — lossless evidence grade).</summary>
    public string OutputExtension { get; set; } = ".wav";

    /// <summary>
    /// Output bit depth for WAV writes (default 24 — forensic delivery grade
    /// with TPDF dither). Ignored by codecs without depth control.
    /// </summary>
    public int OutputBitDepth { get; set; } = 24;

    /// <summary>
    /// Embed the forensic evidence payload (BWF bext + CFGR chain JSON) into
    /// WAV outputs. Default true; only applies when the output codec is WAV.
    /// </summary>
    public bool EmbedEvidenceInOutput { get; set; } = true;

    /// <summary>
    /// Write an append-only hash-chained audit log
    /// (<c>&lt;output&gt;.audit.jsonl</c>) recording ingest, every process
    /// applied, and export. Default true.
    /// </summary>
    public bool WriteAuditTrail { get; set; } = true;

    /// <summary>
    /// Run pre-processing authenticity checks (container forensics, MP3
    /// frame analysis, splice detection, ENF extraction) and embed the
    /// findings in the report. The PCM analyses add noticeable time on long
    /// files; disable for bulk throughput runs. Default true.
    /// </summary>
    public bool RunAuthenticityChecks { get; set; } = true;

    /// <summary>
    /// Write a residual ("removed signal") WAV alongside the output —
    /// <c>&lt;output&gt;.residual.wav</c> — containing input − output.
    /// Listening to it proves whether speech was stripped (over-processing)
    /// or only noise/hum was removed. Costs one extra PCM clone + WAV write.
    /// Default false.
    /// </summary>
    public bool WriteResidualBus { get; set; }

    /// <summary>
    /// Compute STOI between the decoded input and processed output and embed
    /// it in the report (<see cref="ForensicReport.StoiInputToOutput"/>).
    /// Measures intelligibility preservation through the chain. Costs a full
    /// extra analysis pass (resample to 10 kHz + STFT). Default false.
    /// </summary>
    public bool ComputeStoi { get; set; }

    /// <summary>
    /// Build an acoustic event index of the input (transients, tonal
    /// segments, speech/silence regions) and write it to
    /// <c>&lt;output&gt;.events.json</c> for no-transcript search.
    /// Costs roughly real-time FFT analysis. Default false.
    /// </summary>
    public bool BuildEventIndex { get; set; }

    /// <summary>
    /// Build a speaker voiceprint index of speech segments (pitch/spectral
    /// features for same-speaker triage) and write it to
    /// <c>&lt;output&gt;.speakers.json</c>. Default false.
    /// </summary>
    public bool BuildSpeakerIndex { get; set; }

    /// <summary>
    /// Optional WSOLA time-stretch factor applied after the restoration
    /// chain (0.5 = half speed for careful transcription, 1.5 = faster).
    /// Pitch-locked via the engine's TimeStretchNode; changes output
    /// duration. Null or 1.0 = off. Default null.
    /// </summary>
    public double? TimeStretchRate { get; set; }

    /// <summary>
    /// Render before/after spectrogram PNGs onto the report for the
    /// forensic dossier. Bounded cost (fixed ~1200×400 raster). Default true.
    /// </summary>
    public bool GenerateSpectrograms { get; set; } = true;

    /// <summary>Preset: the standard Phase-1 restoration chain.</summary>
    public static RestorationOptions Standard() => new()
    {
        Declip = new DeclipProcessor(),
        Declick = new DeclickProcessor(),
        Dehum = new DehumProcessor(),
        Loudness = new LoudnessNormalizeProcessor(),
    };
}

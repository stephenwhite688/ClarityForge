namespace ClarityForge.UI;

/// <summary>
/// Built-in user manual for the Help window. Content is structured as
/// chapters containing sections so the help index can offer both
/// chapter-level and section-level (word/phrase) navigation.
/// </summary>
internal static class ManualContent
{
    public sealed class Section
    {
        public required string Heading { get; init; }
        public required string Body { get; init; }
    }

    public sealed class Chapter
    {
        public required string Title { get; init; }
        public string Intro { get; init; } = "";
        public List<Section> Sections { get; } = new();
    }

    public const string ProductName = "ClarityForge";
    public const string ProductTagline = "Audio Forensic Workstation";
    public const string SupportEmail = "stephenwhite688@btinternet.com";

    public static readonly IReadOnlyList<Chapter> Chapters = Build();

    private static List<Chapter> Build() => new()
    {
        new Chapter
        {
            Title = "1. Getting Started",
            Intro = "ClarityForge is a Windows audio-forensics workstation. It loads an " +
                    "exhibit, lets you inspect and restore it non-destructively, and " +
                    "produces a restored WAV plus a tamper-evident forensic report. " +
                    "This chapter gets you from launch to your first processed file.",
            Sections =
            {
                new() { Heading = "Quick setup (60 seconds)", Body =
                    "1. Launch ClarityForge.exe (the UI build under src\\UI output, or the " +
                    "installed copy).\n" +
                    "2. Click LOAD EXHIBIT… in the Evidence Vault (left dock) and pick an " +
                    "audio file — WAV, FLAC, MP3, OGG, M4A/AAC, WMA, OPUS and more are " +
                    "decoded automatically.\n" +
                    "3. Optionally type a Case ID and Examiner name in the top bar — they " +
                    "are stamped into the audit trail and report.\n" +
                    "4. Leave MASTER (read-only) checked while inspecting. Uncheck it only " +
                    "when you intend to edit — edits always apply to a working copy; the " +
                    "source file on disk is never modified.\n" +
                    "5. Press RUN (top bar) to run the enabled processor chain, or just " +
                    "play the exhibit to audition it." },
                new() { Heading = "Tour of the screen", Body =
                    "Top bar: case/examiner fields, exhibit name + SHA-256 badge, " +
                    "MASTER toggle, transport, RUN / Batch / A-B, and the options row " +
                    "(WSOLA stretch, EQ reference, Audit log, IER score, BLIND).\n" +
                    "Evidence strip: SUB translator, TRANSCRIBE, REPORT, INSPECT, dose " +
                    "meter, HP profile, LOCK and HELP.\n" +
                    "Centre: Evidence Vault (left), Timeline lanes (top), Spectral Canvas " +
                    "(main). Bottom: Processor Chain node graph, with the tabbed forensic " +
                    "inspector docked on the right when INSPECT is on.\n" +
                    "Status bar (bottom): one-line feedback for whatever you just did." },
                new() { Heading = "First listen", Body =
                    "Press Play. The playhead sweeps the spectral canvas and the position " +
                    "counter (top bar) shows time. Drag on the timeline to seek. Use the " +
                    "J / K / L keys while playing to shuttle — see 'Transport & shuttle' " +
                    "in chapter 6 for speeds." },
            },
        },
        new Chapter
        {
            Title = "2. Loading Exhibits & Chain of Custody",
            Intro = "Every loaded file is treated as evidence: hashed, logged, and never " +
                    "written to. All destructive work happens on an in-memory working copy.",
            Sections =
            {
                new() { Heading = "Loading a file", Body =
                    "LOAD EXHIBIT… opens a file picker filtered to common forensic " +
                    "formats. On load you get: the exhibit name and a green SHA-256 " +
                    "badge in the top bar, container/format details in the inspector's " +
                    "File tab, a spectrogram on the canvas, and a lane on the Timeline. " +
                    "The Evidence Vault panel (left) shows technical info about the file." },
                new() { Heading = "Formats & decode provenance", Body =
                    "Native decode: WAV, FLAC, MP3, OGG Vorbis, AAC/HE-AAC (ADTS and " +
                    "M4A/MP4), WMA, ALAC, Opus, WavPack and more. DSD is not supported. " +
                    "The File tab records which decoder backend handled the file — " +
                    "verified/deterministic decoders are flagged, which matters for " +
                    "reproducibility claims." },
                new() { Heading = "Working copy vs evidence", Body =
                    "MASTER (read-only) ON = you are only measuring and listening; the " +
                    "inspector and chain show evidence state. MASTER OFF = edits apply to " +
                    "the working copy in memory. RUN writes results to a NEW file under " +
                    "<exhibit folder>\\.clarityforge\\output\\ — the original is " +
                    "untouched. Pin-region Extract/Enhance similarly write new WAVs with " +
                    ".provenance.json sidecars recording parent hash and frame range." },
                new() { Heading = "Audit trail", Body =
                    "Every significant action (load, run, lock, preset change, blind " +
                    "session, region extract) is appended to the hash-chained audit " +
                    "ledger in the inspector's Audit tab when audit output is enabled. " +
                    "The Audit log button (options row) jumps straight to it." },
            },
        },
        new Chapter
        {
            Title = "3. Spectral Canvas",
            Intro = "The centre stage: spectrogram with waveform overlay, playhead, " +
                    "anomaly markers, ENF lane and splice-suspect ticks.",
            Sections =
            {
                new() { Heading = "Zoom, pan & selection", Body =
                    "Mouse wheel zooms the time axis around the cursor; drag to pan; " +
                    "ZOOM FULL (canvas control / double-click empty space where " +
                    "supported) resets the view. Drag a rubber-band (lasso) over a " +
                    "region to select it — a floating HUD offers actions for that " +
                    "selection." },
                new() { Heading = "Lasso actions (HUD)", Body =
                    "Attenuate — reduce level in the selected time/frequency region.\n" +
                    "Noise Print — capture the selection as the noise profile for " +
                    "spectral denoise.\n" +
                    "Inspect — detailed region measurements.\n" +
                    "Interp — interpolate/repair the selection from surroundings.\n" +
                    "Rev / Del — reverse or delete the selection.\n" +
                    "Copy / Patch — copy the patch and paste it elsewhere (spectral " +
                    "surgery).\n" +
                    "FindSim — locate similar spectral regions.\n" +
                    "Solo — audition only the selection.\n" +
                    "Comb −12 dB / Comb +8 dB — harmonic-comb gain across all harmonics " +
                    "of the detected fundamental (visible when the comb brush is armed)." },
                new() { Heading = "Harmonic comb brush", Body =
                    "Hold Alt and scroll the mouse wheel over the canvas to arm the " +
                    "comb brush. It auto-detects the fundamental and spawns a ladder of " +
                    "lines at integer multiples (1f, 2f, 3f…). Painting with it lifts or " +
                    "suppresses an entire harmonic stack — voice or buzz — without " +
                    "touching the gaps. Scroll again to change depth, Alt+wheel to " +
                    "adjust." },
                new() { Heading = "ENF lane & splice suspects", Body =
                    "When the electric-network-frequency hum locks (50/60 Hz), a thin " +
                    "lane appears under the spectrogram showing hum amplitude, " +
                    "instantaneous frequency deviation, and ticks marking " +
                    "spectral-discontinuity edit suspects found by the splice scan. " +
                    "Right-click / context menu offers ENF grid matching." },
                new() { Heading = "A/B spectrogram layers", Body =
                    "After a RUN, the processed spectrogram can be overlaid and toggled " +
                    "against the original (A/B button cycles before/after monitoring; " +
                    "the canvas shows the matching layer)." },
            },
        },
        new Chapter
        {
            Title = "4. Timeline & Multi-Track Lanes",
            Intro = "Lanes share the exhibit's time axis — synced to the spectral " +
                    "canvas view window — so multiple recordings can be aligned and " +
                    "compared.",
            Sections =
            {
                new() { Heading = "Lanes & navigation", Body =
                    "The exhibit gets the EXHIBIT lane automatically. + Ref track loads " +
                    "a second recording as its own lane for alignment work. Click a " +
                    "lane to mark a candidate position; double-click seeks the exhibit. " +
                    "Remove deletes a lane; the lane row height grows with lane count." },
                new() { Heading = "Clock-drift compensation", Body =
                    "Consumer recorders drift. Workflow: click a matching event on " +
                    "each lane, press Pin A on one and Pin B on the other, then " +
                    "Measure drift — the app reports the clock ratio in ppm. " +
                    "Compensate applies WSOLA-based correction and the lane redraws on " +
                    "the corrected buffer. Clear pins / Remove reset the state." },
                new() { Heading = "Pin-region Extract & Enhance", Body =
                    "Pins on the EXHIBIT lane define a region (Pin A = start, Pin B = " +
                    "end). Extract writes that span to a new WAV plus a " +
                    ".provenance.json sidecar (parent SHA-256, frame-accurate range) " +
                    "and loads it as a new exhibit. Enhance runs the enabled chain on " +
                    "the pinned span and splices the result back with edge crossfades." },
            },
        },
        new Chapter
        {
            Title = "5. Processor Chain (Node Graph)",
            Intro = "The bottom dock renders the restoration chain as nodes, left to " +
                    "right in processing order.",
            Sections =
            {
                new() { Heading = "Using the graph", Body =
                    "Click a node to enable/disable it. Drag a node horizontally to " +
                    "reorder the pipeline — order matters (e.g. declick before " +
                    "dehiss). Drag empty space to pan. After a RUN, each node shows " +
                    "its processing stats. PROCESSOR CHAIN strip tag and ENF strip " +
                    "labels sit on the group captions." },
                new() { Heading = "The processors", Body =
                    "declip — remove clipped samples.\n" +
                    "declick — impulse-click repair.\n" +
                    "decrackle — broadband crackle suppression.\n" +
                    "dethump — low-frequency thump/transient removal.\n" +
                    "spectralrepair — attenuate/interpolate damaged spectral regions.\n" +
                    "tonenotch — narrow notch filters for tones.\n" +
                    "dehum — fundamental + harmonic hum removal (50/60 Hz aware).\n" +
                    "dehiss — broadband noise reduction via spectral subtraction.\n" +
                    "dereverb — WPE-style reverberation suppression.\n" +
                    "voiceiso — harmonic/percussive voice isolation.\n" +
                    "neuralden — neural denoiser.\n" +
                    "comb — adaptive feedback comb (reverb/echo) suppression.\n" +
                    "whisper — whisper/low-level speech boost.\n" +
                    "bwext — bandwidth extension for band-limited sources.\n" +
                    "eqmatch — match tonal balance to a reference file (set EQ ref " +
                    "in the options row).\n" +
                    "loudness — BS.1770 normalisation to -23 LUFS with true-peak " +
                    "control.\n" +
                    "ambi — Ambisonics/spatial processing node.\n" +
                    "spksep — speaker separation." },
                new() { Heading = "Parameter overrides", Body =
                    "The inspector's Params tab accepts per-processor overrides, one " +
                    "per line: <processor>.<Property> = <value>. Examples:\n" +
                    "    dehum.FundamentalHz = 100\n" +
                    "    dehiss.OverSubtraction = 3\n" +
                    "    dethump.DuckFloor = 0.05\n" +
                    "The Voice tab provides sliders for voiceiso / neuralden / spksep " +
                    "parameters without typing overrides." },
                new() { Heading = "Forensic LOCK", Body =
                    "The LOCK checkbox (evidence strip) disables the chain graph and " +
                    "inspector so nothing can be altered accidentally during " +
                    "playback or a court demonstration. The state change is written " +
                    "to the audit log." },
            },
        },
        new Chapter
        {
            Title = "6. Monitoring, Transport & Shuttle",
            Intro = "Listen to evidence, the working copy, or just the residual — " +
                    "what the chain removed.",
            Sections =
            {
                new() { Heading = "Transport", Body =
                    "Play / Stop control the monitor. The position counter shows " +
                    "time; click the timeline to seek. MASTER mode monitors the " +
                    "pristine source; WORKING mode monitors the processed copy." },
                new() { Heading = "Shuttle keys (J / K / L)", Body =
                    "While playing:\n" +
                    "  J — slow shuttle (0.5×; Shift+J = 0.25×; Ctrl+J = 0.05× varispeed)\n" +
                    "  L — fast shuttle (2×; Shift+L = 4×; Ctrl+L = 8× varispeed)\n" +
                    "  K — pause (button shows Resume)\n" +
                    "Release J/L to return to 1×. Rates 0.25–4× are pitch-preserved " +
                    "(WSOLA); the extreme Ctrl speeds fall back to varispeed so the " +
                    "tape slows and pitch bends like a reel-to-reel." },
                new() { Heading = "Residual & A/B", Body =
                    "Δ Residual solos the residual bus — the delta between input and " +
                    "output — so you can hear exactly what processing removed. It " +
                    "requires forensic residual output (enable it and RUN first). " +
                    "A/B toggles monitoring between the before and after versions " +
                    "of the loaded material." },
                new() { Heading = "Listening dose meter", Body =
                    "The dose bar + label (evidence strip) estimate your playback " +
                    "exposure: ~dB SPL, LAeq, peak, and accumulated NIOSH-style dose " +
                    "percentage calibrated by the HP profile combo (reference / IEM / " +
                    "planar). At ≥50% the label turns amber; at ≥100% you get a " +
                    "fatigue-risk warning — auditory illusions become likely and " +
                    "findings made beyond that point are less defensible." },
                new() { Heading = "Sub-harmonic translator", Body =
                    "SUB (evidence strip) renders a pitch-shifted monitor at ÷2, ÷4 " +
                    "or ÷8 — bringing ultrasonic content (>20 kHz switching tones, " +
                    "whistles, tampering artefacts) down into hearing range without " +
                    "changing duration. Click cycles ÷1 → ÷2 → ÷4 → ÷8 → off." },
                new() { Heading = "WSOLA stretch & EQ match", Body =
                    "WSOLA checkbox + rate field applies pitch-preserving time-stretch " +
                    "to the monitor. EQ ref… points at a reference recording; the " +
                    "eqmatch processor then matches the exhibit's tonal balance to " +
                    "it during RUN." },
            },
        },
        new Chapter
        {
            Title = "7. Spatial & Voice Tools",
            Intro = "The Monitor Field box (Evidence Vault) holds binaural spatial " +
                    "controls for separating overlapping voices.",
            Sections =
            {
                new() { Heading = "Field pad", Body =
                    "The Field pad adjusts stereo balance and width of the monitor " +
                    "feed live — useful for bringing a quiet voice forward before " +
                    "processing." },
                new() { Heading = "SRC A / SRC B pads", Body =
                    "Two spatial pads place sources in the binaural field (azimuth, " +
                    "elevation, distance) to exploit the cocktail-party effect — " +
                    "put competing speakers left and right in headphones. Engaged " +
                    "pads feed the dual-binaural monitor path." },
                new() { Heading = "Voice tab", Body =
                    "Inspector → Voice provides sliders for voice isolation, neural " +
                    "denoise and speaker-separation parameters — friendlier than " +
                    "typed overrides. Speaker separation feeds the SRC pads so each " +
                    "detected speaker can be panned independently." },
                new() { Heading = "Vowel (formant) widget", Body =
                    "Inspector → Vowel shows a live F1/F2 vowel-space plot. As the " +
                    "playhead crosses a disputed syllable, the trace shows the " +
                    "speaker's vocal-tract resonance — objective evidence for " +
                    "'is that an ah or an oh' disputes." },
            },
        },
        new Chapter
        {
            Title = "8. Forensics, Reports & Batch",
            Intro = "ClarityForge's outputs are built to survive scrutiny: measured, " +
                    "hashed, and reproducible.",
            Sections =
            {
                new() { Heading = "Authenticity checks", Body =
                    "On load/run the forensic analysis covers: ENF hum lock " +
                    "(frequency, stability, confidence), splice/edit-suspect " +
                    "detection (spectral discontinuities flagged on the canvas), " +
                    "MP3-compression forensics, and synthetic-speech analysis. " +
                    "Findings land in the Report tab and the .forensic.json file." },
                new() { Heading = "Inspector tabs", Body =
                    "Report — latest forensic report text.\n" +
                    "Audit — hash-chained action ledger.\n" +
                    "File — container/codec/provenance details.\n" +
                    "Params — processor override editor.\n" +
                    "Voice — voice-chain sliders.\n" +
                    "Vowel — formant plotter.\n" +
                    "Transcript — word-timestamped speech-to-text with speaker " +
                    "labels (TRANSCRIBE button generates it).\n" +
                    "Copilot — tier-2 assistive LLM: ask questions about the " +
                    "transcript/report. Copilot output is NOT evidence and is " +
                    "labelled as such.\n" +
                    "Presets — save/load/delete named parameter presets." },
                new() { Heading = "RUN outputs", Body =
                    "RUN writes to <exhibit>\\.clarityforge\\output\\: the restored " +
                    "WAV (PCM with BWF bext + CFGR reproducibility chunks), a " +
                    ".forensic.json report, and a .dossier.html human-readable " +
                    "dossier. The Report tab and REPORT button surface the same " +
                    "data in-app." },
                new() { Heading = "Batch processing", Body =
                    "Batch… runs the enabled chain over every audio file in a " +
                    "chosen folder and reports succeeded/failed counts when done. " +
                    "Outputs follow the same .clarityforge\\output convention." },
                new() { Heading = "Command-line front-end", Body =
                    "The companion CLI (ClarityForge.Cli) exposes the same engine " +
                    "headlessly: restore, compare and batch subcommands. Run " +
                    "ClarityForge.Cli --help for usage — useful for scripted or " +
                    "overnight batch runs." },
            },
        },
        new Chapter
        {
            Title = "9. Blind Mode & Inter-Examiner Reliability",
            Intro = "Confirmation bias is the biggest threat to forensic credibility. " +
                    "Blind mode seals case data while you listen.",
            Sections =
            {
                new() { Heading = "Entering blind mode", Body =
                    "Press BLIND (options row) or Ctrl+Shift+B. Case ID, examiner, " +
                    "exhibit name, hash badge and evidence info are masked; the A/B " +
                    "stream letters are randomly mapped so you can't tell which " +
                    "side is processed. The inspector is replaced by a blind log — " +
                    "type only what you hear." },
                new() { Heading = "Leaving & scoring", Body =
                    "BLIND/UNBLIND (or Ctrl+Shift+B) lifts the curtain, restores all " +
                    "metadata, and writes the blind log to " +
                    "<exhibit>\\.clarityforge\\blind-<timestamp>.txt, audited. " +
                    "When two examiners' logs exist for the same exhibit, the IER " +
                    "score button compares them (lexical overlap) for an " +
                    "inter-examiner reliability figure you can cite." },
            },
        },
        new Chapter
        {
            Title = "10. Presets & Task Layouts",
            Intro = "Save your parameter setups and rearrange the UI for the job.",
            Sections =
            {
                new() { Heading = "Task presets (top options row)", Body =
                    "The Task dropdown rearranges panels for common workflows: " +
                    "Default layout, 01 Authentication (maximises hex/file view, " +
                    "ENF lane, anomaly display), 02 Speech Clarification (maximises " +
                    "canvas, chain, spatializer), 03 Acoustic Ballistics " +
                    "(millisecond/distance ruler for muzzle-blast vs crack timing), " +
                    "04 Court Presentation (clean waveform, transcript, RAW/" +
                    "ENHANCED only)." },
                new() { Heading = "Parameter presets (inspector → Presets)", Body =
                    "Save current… stores the enabled chain + parameter overrides " +
                    "under a name; Load applies it; Delete removes; Refresh " +
                    "re-reads the store. Presets persist between sessions." },
            },
        },
        new Chapter
        {
            Title = "11. Keyboard & Mouse Reference",
            Intro = "Every gesture and shortcut in one place.",
            Sections =
            {
                new() { Heading = "Keyboard", Body =
                    "J — shuttle slower while playing (Shift = slower still, " +
                    "Ctrl = ultra-slow varispeed).\n" +
                    "L — shuttle faster (Shift/Ctrl = faster still).\n" +
                    "K — pause / resume.\n" +
                    "Ctrl+Shift+B — toggle blind mode.\n" +
                    "Release J/L returns playback to 1×." },
                new() { Heading = "Mouse on the spectral canvas", Body =
                    "Wheel — zoom time around cursor.\n" +
                    "Drag — pan.\n" +
                    "Middle-drag — pan (alternate).\n" +
                    "Lasso (left-drag region) — opens the action HUD.\n" +
                    "Alt + wheel — arm/adjust the harmonic comb brush.\n" +
                    "Click timeline — seek. Double-click lane — seek." },
                new() { Heading = "Mouse on the node graph", Body =
                    "Click node — enable/disable.\n" +
                    "Drag node horizontally — reorder chain.\n" +
                    "Drag empty space — pan the strip." },
            },
        },
        new Chapter
        {
            Title = "12. Troubleshooting & Known Limits",
            Sections =
            {
                new() { Heading = "Common issues", Body =
                    "File won't load — confirm the extension is supported and the " +
                    "file isn't corrupt; check the File tab for the decode backend " +
                    "used.\n" +
                    "No residual bus — enable forensic residual output and RUN " +
                    "before pressing Δ Residual.\n" +
                    "Inspector hidden — press INSPECT (evidence strip) or the " +
                    "Audit log button.\n" +
                    "Controls disabled — LOCK is on; uncheck it.\n" +
                    "Shuttle has no effect — playback must be running and not " +
                    "paused (press K/Resume first if paused)." },
                new() { Heading = "Known limits", Body =
                    "DSD files are not decoded (needs an external DSD library).\n" +
                    "No multi-touch/stylus gestures — the workstation is " +
                    "mouse/keyboard driven.\n" +
                    "Copilot features need a configured LLM endpoint; its output is " +
                    "assistive only and never evidence.\n" +
                    "Very long files are processed in memory-backed chunks; extreme " +
                    "durations may be slow — use Batch for unattended runs." },
            },
        },
    };
}

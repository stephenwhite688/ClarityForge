# ClarityForge — Product Specification (v3, Release)

Audio forensic analysis and restoration workstation for Windows.
Version 1.0.0 — evaluation release.

ClarityForge takes damaged or suspicious audio "exhibits" and produces a
restored working copy plus a tamper-evident forensic report: loudness and
spectral measurements before/after, a hash-chained audit log, codec
provenance, and artefacts (residual bus, event index, speaker voiceprints,
HTML dossier) that can be attached to a case file.

Built on the open-source **AudioForge SoundEngine** (.NET 10, Windows).

---

## 1. Requirements

| Item | Requirement |
|---|---|
| OS | Windows 10/11 (x64). WinForms workstation UI |
| Runtime | **None** — the installer ships a self-contained .NET 10 build |
| Disk | ~150 MB installed (self-contained runtime included) |
| Display | 1280×720 minimum recommended; dark theme throughout |
| Input | Mouse + keyboard. Multi-touch/stylus not supported |

## 2. Installation

Run `ClarityForge-Setup-1.0.0.exe`:

1. Accept the **Evaluation License Agreement** (EULA.txt is also
   installed with the program and reproduced in §12).
2. Choose the install directory (default `%ProgramFiles%\ClarityForge`,
   per-user installs supported).
3. Finish — a Start Menu shortcut and optional desktop icon are created;
   an uninstaller is registered in Windows Settings → Apps.

Installed layout:

```
<install dir>\
  ClarityForge.exe        workstation UI
  cli\ClarityForge.exe    headless CLI (restore / compare / batch)
  docs\                   this specification, user manual sources, EULA.txt
  clarityforge.png/.ico   application icons
```

## 3. Chain of custody model

- The **source file is never modified**. All processing happens on an
  in-memory working copy.
- Every load computes and displays a **SHA-256 badge**; loads, runs,
  edits and exports are appended to a **hash-chained audit ledger**
  (inspector → Audit tab; `Audit log` button in the top options row).
- RUN outputs land in `<exhibit>\.clarityforge\output\` — never beside
  or over the original.
- Pin-region extract/enhance writes new WAVs **with `.provenance.json`
  sidecars** recording parent SHA-256 and frame-accurate ranges.
- WAV outputs embed **BWF `bext` + `CFGR`** chunks (reproducibility
  evidence) and a coding-history `LIST/INFO` block.

## 4. User interface

Dark-theme workstation, five regions:

- **Top bar** — Case ID / Examiner fields, exhibit name + hash badge,
  MASTER (read-only) toggle, transport (Play/Stop/Δ Residual/position),
  RUN / Batch / A-B, options row (WSOLA stretch + rate, EQ reference,
  Audit log, IER score, BLIND).
- **Evidence strip** — SUB translator, TRANSCRIBE, REPORT, INSPECT,
  listening-dose meter + headphone profile, LOCK (forensic lock),
  HELP.
- **Centre** — Evidence Vault (left: file info + Monitor Field pads),
  Timeline lanes (top), Spectral Canvas (main).
- **Bottom** — Processor Chain node graph; tabbed forensic inspector
  docked right when INSPECT is enabled.
- **Status bar** — one-line action feedback.

### 4.1 Spectral Canvas

Spectrogram + waveform overlay, playhead, anomaly markers, ENF lane,
splice-suspect ticks, A/B layer toggle.

| Gesture | Action |
|---|---|
| Wheel | Zoom time axis at cursor |
| Drag / middle-drag | Pan |
| Lasso (left-drag region) | Opens action HUD: Attenuate, Noise Print, Inspect, Interp, Rev, Del, Copy, Patch, FindSim, Solo, Comb −12/+6 dB |
| Alt + wheel | Arm/adjust harmonic comb brush (integer-multiple ladder) |

### 4.2 Timeline lanes

Each recording gets a lane sharing the exhibit time axis (synced to the
canvas view window). Commands on the Timeline caption: `+ Ref track`,
`Pin A`, `Pin B`, `Measure drift`, `Compensate`, `Remove`,
`Clear pins`, `Extract`, `Enhance`. Double-click seeks.

- **Clock-drift compensation** — pins on two lanes measure the clock
  ratio (ppm); Compensate applies WSOLA correction and redraws the lane
  on the corrected buffer.
- **Pin-region Extract** — writes the pinned span to WAV +
  `.provenance.json`, loads it as a new exhibit.
- **Pin-region Enhance** — runs the enabled chain on the span and
  splices back with edge crossfades.

### 4.3 Processor Chain (node graph)

Click toggles a node; horizontal drag reorders the pipeline; per-node
post-run stats are shown on the card.

| # | Processor | Function |
|---|---|---|
| 1 | declip | Clipped-sample detection & repair |
| 2 | declick | Impulse click repair |
| 3 | decrackle | Broadband crackle suppression |
| 4 | dethump | LF thump/transient removal |
| 5 | spectralrepair | Attenuate/interpolate damaged spectral regions |
| 6 | tonenotch | Narrow tone notches |
| 7 | dehum | Fundamental + harmonic hum removal (50/60 Hz) |
| 8 | dehiss | Spectral-subtraction broadband denoise |
| 9 | dereverb | WPE-style reverberation suppression |
| 10 | voiceiso | Harmonic/percussive voice isolation |
| 11 | neuralden | Neural denoiser |
| 12 | comb | Adaptive comb (echo/reverb) suppression |
| 13 | whisper | Whisper / low-level speech boost |
| 14 | bwext | Bandwidth extension for band-limited sources |
| 15 | eqmatch | Match tonal balance to a reference file |
| 16 | loudness | BS.1770 normalise to −23 LUFS, true-peak limited |
| 17 | ambi | Ambisonics/spatial node |
| 18 | spksep | Speaker separation |

**Parameter overrides** (inspector → Params): `<processor>.<Property> =
<value>` per line, e.g. `dehum.FundamentalHz = 100`. The Voice tab
offers sliders for voiceiso / neuralden / spksep.

**LOCK** disables chain + inspector edits (audited) for playback or
court demonstration.

### 4.4 Monitor & transport

- Play/Stop, timeline seek, MASTER vs WORKING monitor source.
- **Shuttle** — J/L while playing: J slow (0.5×; Shift 0.25×; Ctrl
  0.05×), L fast (2×; Shift 4×; Ctrl 8×); K pause; release returns 1×.
  0.25–4× is pitch-preserved (WSOLA); extreme speeds are varispeed.
- **Δ Residual** — solos the residual bus (input − output); requires
  forensic residual output enabled and a RUN first.
- **A/B** — toggles before/after monitoring.
- **Dose meter** — estimated dB SPL / LAeq / peak / NIOSH-style dose %
  calibrated by HP profile (reference / sensitive IEM / planar /
  unknown). ≥50% amber, ≥100% fatigue-risk warning.
- **SUB** — sub-harmonic translator ÷2/÷4/÷8 bringing ultrasonic
  content into hearing range.
- **WSOLA stretch** — pitch-preserving time-stretch on the monitor.
- **EQ ref** — reference file for the eqmatch processor.

### 4.5 Spatial & voice

Monitor Field pad (balance/width), SRC A/B binaural spatial pads
(azimuth/elevation/distance → dual-binaural monitor), Voice tab sliders,
speaker separation feeding per-speaker panning, Vowel tab F1/F2
formant plotter.

### 4.6 Forensic inspector tabs

Report · Audit · File · Params · Voice · Vowel · Transcript · Copilot ·
Presets.

- **Transcript** — offline speech-to-text with word timestamps and
  speaker labels (TRANSCRIBE button).
- **Copilot** — tier-2 assistive LLM Q&A over the transcript/report.
  Output is labelled assistive-only and is **never evidence**.
- **Presets** — save/load/delete named chain+parameter presets.

### 4.7 Blind mode & IER

`BLIND` button or **Ctrl+Shift+B** seals case metadata, randomises the
A/B stream mapping (STREAM X/Y), and replaces the inspector with a
blind log. UNBLIND restores everything, writes
`blind-<timestamp>.txt` under `.clarityforge\`, and audits the event.
The **IER score** button compares the two most recent blind logs
(lexical-overlap inter-examiner reliability) when a second examiner's
log exists.

### 4.8 Task presets

Top options row dropdown: Default · 01 Authentication · 02 Speech
Clarification · 03 Acoustic Ballistics · 04 Court Presentation —
rearranges panels per workflow.

### 4.9 HELP

`HELP` button beside LOCK opens the built-in manual: 12 chapters /
~40 sections, live word/phrase search with section-level navigation,
and an About pane (icon, version, support contact).

## 5. Forensic capabilities

- SHA-256 chain-of-custody hashing on input and output
- ENF / splice / MP3-compression / synthetic-speech authenticity checks
- Residual bus (input − output) for A/B delta verification
- STOI intelligibility metric, acoustic event index, speaker index
  (voiceprints)
- Decoder provenance — reports which backend decoded the file and
  whether it is a verified/deterministic decoder
- Hash-chained audit log; BWF/CFGR evidence embedding in WAV outputs
- Non-destructive working copies — source never modified

## 6. Audio formats

| Backend | Formats |
|---|---|
| Engine-native | WAV, FLAC, MP3, OGG Vorbis, AAC/HE-AAC ADTS, M4A/MP4 AAC, WMA, ALAC, Opus, WavPack, Musepack, TTA, APE |
| OS decoder | Media Foundation fallback (ALAC etc.) |
| ffmpeg subprocess | Opus, WavPack, Musepack, TTA, APE, HLS, non-ADTS radio |
| Not supported | **DSD** (requires external libdsd2pcm) |

Write path: WAV PCM 8/16/24/32-bit int + float32 with TPDF dither,
BWF `bext`, `CFGR` provenance chunk, `LIST/INFO` tags; FLAC encode is
supported losslessly.

## 7. RUN outputs

Per run, under `<exhibit>\.clarityforge\output\`:

- `*.wav` — restored audio with embedded evidence chunks
- `*.forensic.json` — machine-readable forensic report
- `*.forensic.dossier.html` — human-readable dossier
- `*.audit.jsonl` — per-file audit log (when audit enabled)
- `*.residual.wav` / `*.residual.csv` — residual bus artefacts
- `*.events.json/.csv` — acoustic event index
- `*.speakers.json` — speaker index / voiceprints

## 8. Command-line interface

`cli\ClarityForge.exe` — headless front-end over the same engine:

```
ClarityForge restore <input> [options]   run the chain, write outputs
ClarityForge compare <a> <b>             forensic comparison
ClarityForge batch <folder> [options]   folder batch run
ClarityForge --help                      full usage
```

See `ClarityForge --help` for flags (chain selection, forensic outputs,
audit trail, report/dossier emission).

## 9. Keyboard & mouse summary

| Input | Action |
|---|---|
| J / L (hold) | Shuttle slower / faster while playing |
| Shift+J/L | Quarter / quadruple shuttle |
| Ctrl+J/L | Ultra-slow / ultra-fast varispeed |
| K | Pause / resume |
| Ctrl+Shift+B | Toggle blind mode |
| Wheel / drag | Canvas time zoom / pan |
| Lasso | Spectral selection → action HUD |
| Alt+wheel | Harmonic comb brush |
| Node click / drag | Toggle / reorder chain processor |

## 10. Performance notes

- Processors run on whole buffers in memory; very long files are
  handled in chunks where supported but extreme durations favour the
  CLI batch path.
- Spectrograms are generated on demand; forensic outputs are off by
  default unless enabled (spectrograms default on).
- The Copilot tab requires a configured LLM endpoint; without one the
  tab is present but non-functional. Copilot output is assistive only.

## 11. Known limitations

- No DSD decode.
- No multi-touch, stylus pressure, or gesture input (WinForms).
- ENF grid *geolocation* database matching is not included — ENF
  analysis reports frequency/stability/confidence and flags splice
  suspects.
- The IER score is a lexical-overlap heuristic, not a statistical
  instrument — explainable in court but not a validated metric.
- Evaluation build: see EULA — production/casework use requires a
  commercial license.

## 12. License

Evaluation License Agreement — see `EULA.txt` (installed alongside the
application and reproduced at first-run acceptance). Summary:
non-exclusive evaluation/test use only; no production or casework use
without a written commercial license; outputs are for evaluation and
must be independently verified; AS-IS, no warranty; liability capped
at amounts paid (zero for this license).

## 13. Document control

| Field | Value |
|---|---|
| Product | ClarityForge — Audio Forensic Workstation |
| Version | 1.0.0 (evaluation) |
| Platform | Windows x64, self-contained .NET 10 |
| Engine | AudioForge SoundEngine (git submodule) |
| Contact | stephenwhite688@btinternet.com |
| Build | `installer\output\ClarityForge-Setup-1.0.0.exe` |

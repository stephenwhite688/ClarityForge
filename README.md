# ClarityForge

<p align="center"><img src="docs/clarityforge-icon.png" width="160" alt="ClarityForge icon" /></p>

Audio forensics and restoration workstation for Windows — built on the
open-source **AudioForge SoundEngine**.

![ClarityForge workstation](docs/ui-screenshot.png)

## What it does

ClarityForge takes damaged or suspicious audio "exhibits" and produces a
restored working copy plus a tamper-evident forensic report: loudness and
spectral measurements before/after, a hash-chained audit log, codec
provenance, and artefacts (residual audition bus, event index, speaker
voiceprints, HTML dossier) that can be attached to a case file.

### Restoration chain (node graph, bottom dock)

De-clip · De-click · De-crackle · De-thump · Spectral repair ·
Tone notch · De-hum · De-hiss · De-reverb (WPE) · Adaptive comb ·
Whisper boost · Bandwidth extension · Loudness normalise (-23 LUFS) ·
WSOLA time-stretch — each node individually bypassable, with
per-processor parameter overrides.

### Forensic capabilities

- SHA-256 chain-of-custody hashing on input and output
- ENF / splice / MP3-compression / synthetic-speech authenticity checks
- Residual bus (input − output) for A/B delta verification
- STOI intelligibility metric, acoustic event index, speaker index
- Hash-chained audit log; WAV outputs embed BWF `bext` + `CFGR`
  reproducibility evidence
- Non-destructive working copies — the source file is never modified

### Interface

Dark-theme workstation layout: spectral canvas with waveform overlay,
wheel-zoom/pan/lasso selection (attenuate, capture noise print, inspect),
node-graph chain editor, tabbed forensic inspector, in-app transport with
residual A/B monitoring, and batch folder processing.

## Installation (end users)

`installer\Output\ClarityForge-Setup-1.0.0.exe` — Inno Setup installer:
license agreement, install-directory choice, Start Menu/desktop
shortcuts, uninstaller. Installs the self-contained workstation UI
(`ClarityForge.exe`), the headless CLI (`cli\ClarityForge.exe`) and
docs. No .NET runtime required. See
[`docs/ClarityForge-Spec-v3.md`](docs/ClarityForge-Spec-v3.md) for the
full product specification. Rebuild with `installer\publish.ps1`.

## Build

Requires the .NET 10 SDK on Windows and the AudioForge SoundEngine
submodule:

```powershell
git submodule update --init --recursive
dotnet build ClarityForge.slnx
```

Run the workstation UI: `src\UI\bin\Debug\net10.0-windows\ClarityForge.exe`
Headless CLI: `src\Cli\bin\Debug\net10.0\ClarityForge.exe` — see
`ClarityForge.Cli --help` for `restore` / `compare` / `batch` commands.

## Specs

Product and UI specifications live in [`docs/`](docs/):

- `ClarityForge spec v1.docx` / `ClarityForge spec v2 - full scope.docx`
- `ClarityForge UI spec part one..four.docx` — workstation UI design
- `ENGINE-GAPS.md` — engine capability notes

## License

Proprietary — all rights reserved. Bundled AudioForge SoundEngine
components remain MIT-licensed.

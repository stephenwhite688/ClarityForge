# ClarityForge — Audio Forensic Workstation

## What it is

ClarityForge is a Windows desktop application for **audio forensic analysis and
restoration**. It combines a deep restoration processor chain with a forensic
evidence workflow — provenance tracking, hash-chained audit logging, and
structured reporting — in a single workstation built for examiners, investigators
and audio professionals who need to authenticate, repair and document recordings.

## How it came about

ClarityForge grew out of **AudioForge SoundEngine**, the real-time audio engine
originally developed for **MusicForge**, a music-production application. While
building the engine we kept hitting the same underlying problem: real-world
recordings are noisy, clipped, compressed, edited and of uncertain provenance —
and no existing tool handled both *restoration* and *verification* in one place.

So the engine grew forensic capabilities, and those capabilities grew into a
product of their own. ClarityForge is what happened when the audio engine met
the courtroom.

## What it does

### Restoration chain

A full processor chain covering the classic forensic restoration workflow:

- **De-clip, de-click, de-crackle, de-thump** — repair recording faults
- **De-hiss, de-hum, WPE de-reverb, adaptive comb** — noise and room removal
- **Spectral repair, bandwidth extension, whisper boost** — recover detail
- **Loudness normalisation, WSOLA time-stretch** — consistent, usable output
- **Neural processors** — DPDFNet denoise, voice isolation, speaker separation
- **Residual bus A/B with STOI scoring** — hear exactly what was removed, and
  measure how much intelligibility was preserved

### Forensic analysis

- **ENF (electrical network frequency) analysis** — hum-lock frequency and
  drift measurement, grid reference matching, splice-suspect flagging
- **Splice/edit detection** — spectral-discontinuity scanning flags likely
  cut/paste points on the timeline (the red ✂ markers)
- **MP3 forensics & synthetic-speech analysis** — compression-artifact and
  AI-voice detection
- **Speaker indexing, event indexing, transcript service** — speaker
  attribution and searchable transcripts
- **Pin-region enhance/extract** — isolate and process a selected time/freq
  region with provenance sidecars, splice results back with crossfades

### Evidence handling

- **Hash-chained audit log** — every operation recorded in a tamper-evident
  chain
- **BWF evidence embedding (CFGR chunks)** — provenance travels inside the
  output file
- **Blind review mode** — casework without bias: hide identifiers and compare
  hypotheses objectively
- **Batch runner, hypothesis runner, IER scoring** — repeatable, testable
  workflows
- **CLI front-end** — the same pipeline scriptable from the command line

## The projects

| Project | Repository |
|---|---|
| **ClarityForge** (this product) | [github.com/stephenwhite688/ClarityForge](https://github.com/stephenwhite688/ClarityForge) |
| AudioForge SoundEngine (audio engine, submodule) | [github.com/stephenwhite688/AudioForge-SoundEngine](https://github.com/stephenwhite688/AudioForge-SoundEngine) |
| MusicForge (the music app the engine was built for) | [github.com/stephenwhite688/Music-Forge](https://github.com/stephenwhite688/Music-Forge) |

## Get it

**Download the installer:**
[github.com/stephenwhite688/ClarityForge/releases/tag/v1.0.1](https://github.com/stephenwhite688/ClarityForge/releases/tag/v1.0.1)

`ClarityForge-Setup-1.0.1.exe` — self-contained Windows installer. No .NET
runtime required. Includes the licence agreement, install-directory choice,
Start Menu and desktop shortcuts, full documentation (`docs/`), and the
in-app HELP manual with chaptered search.

Requirements: Windows 10/11 x64.

## Licence

ClarityForge is released under a **proprietary evaluation licence** — free to
evaluate and test. Production or casework use requires a commercial licence.
See `EULA.txt` (installed to `docs\`) for full terms. Third-party components
(SoundEngine MIT, libFLAC, libfaad2, ONNX Runtime, etc.) remain under their
own licences.

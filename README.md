# ClarityForge

Audio forensics and restoration workstation for Windows — declip, declick,
de-hum, loudness normalisation, spectral repair, batch processing and
forensic reporting, built on the open-source **AudioForge SoundEngine**.

Status: Phase 1 scaffold. See the product specification in the MusicForge
repo under `Specs/NEXT PROJECTS SPECS/ClarityForge spec.docx`.

## Build

Requires the .NET 10 SDK on Windows and the AudioForge SoundEngine
submodule:

```powershell
git submodule update --init --recursive
dotnet build ClarityForge.slnx
```

## License

Proprietary — all rights reserved. Bundled AudioForge SoundEngine
components remain MIT-licensed.

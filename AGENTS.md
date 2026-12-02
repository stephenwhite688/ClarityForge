# ClarityForge — agent notes

## Layout

- `src/AudioForge.SoundEngine/` — engine **git submodule** (separate repo,
  `stephenwhite688/AudioForge-SoundEngine`). Commit/push inside it
  separately, then bump the gitlink in this repo.
- `src/Processing/ClarityForge.Processing/` — forensic pipeline: options,
  processors, report, dossier, batch/hypothesis runners.
- `src/AudioForge.SoundEngine/src/Sound Engine/AudioForge.Analysis/` —
  analysis primitives (EventIndexer, SpeakerIndexer, EnfAnalyzer,
  SpliceDetector, Mp3Forensics, SyntheticSpeechAnalyzer, PitchTracker).
- `src/AudioForge.SoundEngine/src/Sound Engine/AudioForge.DSP/Analysis/` —
  spectral engines (Stft/OLA, ConstantQ, WpeDereverb, FFT).
- `src/UI/` — WinForms workstation shell (`ClarityForge.exe`).
- `src/Cli/` — console front-end (`ClarityForge.exe`, same assembly name
  in different output dir).

## Build / test

- Solution: `ClarityForge.slnx` (slnx format, .NET 10).
- `dotnet build src/Processing/ClarityForge.Processing/ClarityForge.Processing.csproj`
- `dotnet build src/UI/ClarityForge.UI.csproj` — WinForms, Windows-only.
- `dotnet build src/Cli/ClarityForge.Cli.csproj`
- Scratch verification harness: `C:\temp\cf-test\Program.cs` — kitchen-sink
  end-to-end checks (pipeline, provenance, FLAC, ENF, splice, dehiss,
  MVDR, WPE, comb, whisper, BW-ext, spectral repair, spectrogram, RF64).
  Run `dotnet run` in `C:\temp\cf-test`.

## Git push gotcha

`git push` hangs on credential prompts non-interactively. Working form:

```
git -c credential.helper= -c 'credential.helper=!gh auth git-credential' push origin main
```

("NativeCommandError" text in output is benign — pushes succeed.)

## Conventions

- Processors implement `IAudioProcessor.Process(float[] interleaved,
  int channels, int sampleRate, CancellationToken)` returning a stats
  dictionary that lands in the forensic report chain.
- New chain processors must be wired in four places: `RestorationOptions`,
  `RestorationPipeline` processor array (fixed order matters),
  `Form1` ChainItems + BuildOptions + ProcessorProps, `Program.cs`
  ChainNames + ProcessorProps.
- Forensic outputs default off unless they are cheap; spectrograms default
  on. Every output is also recorded in the hash-chained audit log when
  `WriteAuditTrail` is enabled.
- Engine changes require: commit+push in submodule, then `git add
  src/AudioForge.SoundEngine` gitlink bump in this repo.

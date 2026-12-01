# ClarityForge — Sound Engine Gap Analysis

Evaluation of `AudioForge.SoundEngine` (submodule `src/AudioForge.SoundEngine`)
against the full forensic module list in `ClarityForge spec v2`.

## Already covered by the engine

| Capability | Engine component | Forensic value |
|---|---|---|
| BS.1770 loudness (integrated/short-term/LRA) | `AudioForge.Analysis.LoudnessMeter` | Broadcast-standard measurement, gated correctly |
| True peak (4x oversampled) | `LoudnessMeter` / `TruePeakNode` | dBTP ceiling enforcement |
| Hum detection (50/60 Hz + harmonics) | `HumDetector` | Auto de-hum targeting |
| Noise-floor spectrum | `NoiseFloorEstimator` | Explicitly designed as spectral-subtraction baseline |
| Decode provenance | `CodecManager.GetTrustForFile` → `DecoderBackend`, `IsVerifiedDecoder` | Rare: tells you if the decoder is deterministic/verified — court-ready metadata |
| Codecs | WAV/FLAC/MP3/OGG/AAC/WMA/ALAC decode | Broad format intake |
| WAV write | `WavWriter` — 8/16/24/32-bit int + float32, TPDF dither | Evidence-grade output already |
| DSP primitives | FFT, biquads, FIR/IIR, convolution, dynamics, resampler | Foundation for all restoration modules |
| Spectrogram/spectrum taps | `AudioForge.Visualization`, `SpectrogramTapNode` | Spectral editor display |
| Plugin hosting | `AudioForge.PluginHost` + CLAP | Third-party restoration modules |

## Gaps — to be built in ClarityForge.Processing (app level)

| Module | What's needed | Engine pieces used |
|---|---|---|
| Dehiss (broadband denoise) | STFT/OLA engine + spectral subtraction + musical-noise shaping | `FFT`, `NoiseFloorEstimator` (its documented purpose) |
| Decrackle | Long-window statistical crackle detection | FFT, median statistics |
| Dethump | LF transient detector + reconstruction | Biquad high-pass, envelope followers |
| Spectral editor | STFT + **inverse STFT/OLA resynthesis** | `FFT`, spectrogram taps — resynthesis is new code |
| Voice isolation (Phase B/C) | Harmonic/percussive separation → trained model | FFT, mid/side; ML runtime later |
| De-reverb | Spectral tail suppression / WPE-style | FFT — hardest classical algorithm |
| EQ matching | Magnitude-response estimation + EQ design | FFT + `GraphicEqNode`/`MasterEQProcessor` — glue work |
| Whole-file memory | Chunked/streaming processor path for very long files | `AudioStream.CreateStreaming` already supports it |

## True engine gaps (worth upstreaming later)

1. **No FLAC encode** — `FlacCodec.CanWrite => false`. Lossless evidence
   alternative to WAV missing. (WAV covers the need for now.)
2. **No ISTFT/OLA resynthesis primitive** — engine analyses spectra but can't
   resynthesise. Needed by spectral editor, dehiss, de-reverb. Belongs in
   `AudioForge.DSP` eventually — MusicForge/MixForge will want it too.
3. **No codec-write bit-depth/dither control** — `WavCodec.WriteAsync` uses the
   stream's `BitsPerSample` (32 via streaming). Workaround: call `WavWriter`
   directly with 24-bit + TPDF. Minor.
4. **No ML inference runtime** — Phase C denoiser/voice models will need
   ONNX Runtime (or similar). App-level dependency, not engine core.
5. **No chunked processor API** — processors are whole-buffer. Fine for
   forensic files (minutes, not hours); revisit for broadcast-length material.

## Verdict

The engine covers roughly **60-70% of the forensic foundation** — and the
covered parts are the hard-won ones (BS.1770, true peak, codec provenance,
verified-decoder flags, WAV write with dither). The missing 30-40% is
algorithmic work that lives naturally in `ClarityForge.Processing` first,
with two pieces (ISTFT/OLA, FLAC encode) worth contributing back to the
engine once proven.

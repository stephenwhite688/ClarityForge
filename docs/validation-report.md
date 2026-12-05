# ClarityForge validation report

Generated 2026-12-05 10:35 — speech-like reference, 8s @ 16000 Hz mono.

| Scenario | Chain | STOI in | STOI out | ΔSTOI | segSNR in | segSNR out | ΔSNR |
|---|---|---|---|---|---|---|---|
| white-noise-10db | dehiss+dehum+loudnorm | 0.956 | 0.953 | -0.003 | 10.5 | 10.4 | -0.1 dB |
| hum-50hz | dehum+comb+loudnorm | 0.994 | 0.994 | -+0.000 | 11.4 | 17.9 | +6.5 dB |
| impulsive | declick+dethump+loudnorm | 0.999 | 0.999 | +0.000 | 30.7 | 30.7 | -0.1 dB |
| crackle | decrackle+loudnorm | 0.986 | 0.983 | -0.003 | 19.7 | 19.6 | -0.2 dB |
| imp-declick-only | declick | 0.999 | 0.999 | +0.000 | 30.7 | 30.7 | -0.1 dB |
| imp-decrackle-only | decrackle | 0.999 | 0.987 | -0.012 | 30.7 | 31.5 | +0.8 dB |
| imp-dethump-only | dethump | 0.999 | 0.999 | +0.000 | 30.7 | 30.7 | -+0.0 dB |
| imp-loudnorm-only | loudnorm | 0.999 | 0.999 | +0.000 | 30.7 | 30.7 | +0.0 dB |
| band-limited | bwext+dehiss+loudnorm | 0.929 | 0.929 | +0.001 | 0.1 | 0.1 | -+0.0 dB |

STOI: higher is better (1.0 = identical to clean reference). segSNR: segmental SNR vs clean, dB.

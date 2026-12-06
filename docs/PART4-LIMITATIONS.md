# UI Spec Part 4 — Platform Limitations (Honest Status)

What shipped vs what is blocked, and why. WinForms is the constraint.

## Shipped

- **TOUCH CONSOLE MODE** — whole-UI ×1.25 scale for finger-sized hit
  targets (`Form.Scale`), audit-logged.
- **Forensic LOCK** — disables node graph + inspector to prevent
  accidental filter changes during playback/court demo.

## Blocked — needs platform work, not feature work

| Spec item | Blocker | Path forward |
|---|---|---|
| Pinch/spread time+freq zoom, 3-finger tape scrub | WinForms exposes no multitouch API | `WM_TOUCH`/`WM_POINTER` WndProc interop (large, janky) or WPF/touch-panel layer |
| Stylus pressure painting (4,096 levels) | Same + needs a new DSP op (per-stroke varying spectral gain — attenuate only does rect+band) | `WM_POINTER` pressure + spectral-brush processor |
| Palm rejection | Requires the same touch stack | Same |
| Multi-fader touch riding | No multitouch | Same; mouse-driven faders possible as degraded version |
| Two-finger XY spatializer | Two pads exist (mouse); two-*finger* needs touch | Same |
| Physical cable patching | Pipeline is an ordered processor list, not a node graph | Pipeline architecture rework first |
| Precision vernier wheel | No rotary knobs exist in the UI yet | Build knobs, then the wheel |
| Tablet companion mode (courtroom remote) | Needs a second app or localhost server pushing read-only state | Separate project: thin web/remote UI + state broadcaster |

## Bottom line

Parts 1–3 of the UI spec are feature-complete. Part 4 is ~15% shipped;
the remainder is gated on either deep Win32 touch interop or a second
application — both are projects, not features. If touch becomes a real
deployment requirement, the honest path is a WPF companion or a touch-panel
front-end talking to the same processing core, not more WinForms plumbing.

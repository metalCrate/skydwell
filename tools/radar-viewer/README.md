# Radar Viewer

A standalone, non-invasive azimuth/range diagnostic display for the Skydwell radar
kernels. It follows the IIR viewer pattern: a small .NET console app serves a
dependency-free HTML canvas UI and talks to its own viewer-owned simulation.

![AESA TWS preset: accumulated dwell footprints, returns, firm tracks and estimated velocity vectors](screenshots/aesa-tws.png)

![Mechanical MSA preset: a single beam raster with returns and firm/coasting track files](screenshots/mechanical-msa.png)

## Run

From the repository root:

```powershell
dotnet run --project tools/radar-viewer/RadarViewer.csproj -c Release
```

Open <http://127.0.0.1:5045/>. Use `--port <port>` to change the port and
`--smoke` for the deterministic headless check.

```powershell
dotnet run --project tools/radar-viewer/RadarViewer.csproj -c Release -- --smoke
```

## What is real, and what the viewer owns

Every displayed beam, return and track comes from calling existing **public**
`SimCore` APIs:

- `ApertureScheduler.Step` schedules electronic or mechanical dwells.
- `WaveformEmitter.Emit` produces each effective footprint and emission.
- `FrontEndReceiver.EvaluateRadarTargets` produces noisy, measured `RfDetection`
  returns from the viewer's RF target descriptors.
- `CounterCountermeasureGate.Evaluate` produces accepted/CCM outcomes.
- `TrackerAndFusion.Step` runs the trackers; `QueryTrack3D` exposes their
  filtered position, velocity and lifecycle.

The viewer owns the synthetic air picture, radar pose and tasking, its random
seed and the display history. It is **not** a live tap into `SimWorld`, and no
`SimCore`, `SimCli`, config, existing IIR viewer or solution file is changed.
The diagnostic `SimWorld` dwell/detection streams remain private and are not
needed by this tool.

The AESA preset starts from the illustrative modern reference parameters and
tunes dwell cadence, budget and tracker initiation for this 12-target closed-loop
demo. Per-track revisit rates are slightly staggered so the shared aperture
generally assigns narrow beams instead of splitting itself many ways at once.
The mechanical preset uses a single gimballed bar with APG-66-style gain and a
multi-target alpha-beta tracker; the tracker pairing and widened footprint are
viewer scenario choices, **not** a claim that the early APG-66 supported
multi-target TWS. Both presets use synthetic targets and link parameters for
legibility, not historical calibration.

Raw receiver returns outside the transmit footprint are still plotted. In the
mechanical preset, only returns from targets inside the emitted footprint are
passed to the tracker; this viewer-owned clean-scenario gate avoids fringe
recoveries seeding ghost track files and keeps the kinematic vectors useful.

## Display semantics

- **Dwell rays:** translucent wedges at the actual scheduled beam direction,
  with the emitted 3 dB half-width. ESA beams widen when allocated less of the
  array. They decay as an afterglow; they are not permanent painted sectors.
- **Accepted returns:** measured range/azimuth dots (not truth positions).
  Rejected CCM detections, if any, draw as coral crosses.
- **Tentative / firm / coasting tracks:** hollow pale triangle / filled mint
  triangle / hollow amber triangle. Coasting tracks have only predicted state.
- **Velocity vector:** the horizontal component of estimated track velocity,
  drawn as a 15-second kinematic tail behind the track symbol. It is not truth
  velocity. The optional ground-truth layer draws scripted targets as coral
  circles and is off by default.

## Controls

| Control | Mouse | Key |
|---|---|---|
| Toggle simulation | Pause / Resume | Space (when focus is not on a checkbox) |
| Advance one 30 Hz display frame | Step | S |
| Reset to the warmed-up start state | Reset | R |
| Select AESA / mechanical preset | Preset cards | A / M |
| Toggle dwell rays / returns / tracks / vectors / truth | Trace layers | B / D / T / V / G |

Mouse clicking a layer keeps normal checkbox behavior. Layer switches are local
to the browser and redraw the current frame immediately.

## HTTP surface

- `GET /` — single-file canvas UI.
- `GET /api/frame?advance=1|0` — advance when playing, then return the display
  trace and telemetry.
- `GET /api/control?action=toggle|play|pause|step|reset` — simulation controls.
- `GET /api/control?mode=aesa|mechanical` — select a viewer preset.
- `GET /api/health` — liveness and mode list.

The server binds loopback only. There are no external web assets, fonts or
NuGet dependencies beyond the existing `SimCore` project reference.

## Files

| File | Role |
|---|---|
| `RadarViewer.csproj` | Standalone .NET 8 executable; references `SimCore`, copies the canvas to output. |
| `Program.cs` | Loopback HTTP server, control endpoint and `--smoke` checks. |
| `RadarDemoSim.cs` | Viewer-owned closed-loop pipeline, history pruning and trace DTOs. |
| `RadarPresets.cs` | ESA and MSA presets, parameters and validation through public `RadarDefinition`. |
| `TargetScript.cs` | Twelve synthetic approaching/crossing RF targets. |
| `index.html` | Self-contained UI, styles and canvas renderer. |

## Smoke evidence

`--smoke` warms both presets for 9.2 s, runs 8 further simulated seconds, parses
the serialized frame, and checks for real beams, accepted returns, firm tracks
and deterministic reset/replay. Latest local run:

- Build: Release, 0 warnings, 0 errors.
- AESA: 12 active firm tracks at 9.2 s and 17.2 s, with both search and track
  dwell history and >3,000 accepted returns produced over the run.
- Mechanical: 12 unique active tracks after warmup (9 firm, 3 coasting), with
  one beam per sampled raster revisit; >100 accepted returns produced.
- Determinism fingerprint after reset/replay: PASS; `SMOKE PASS`.
- Browser check (Playwright Chromium): mode switching, pause/resume, step
  (+0.0333 s each), reset, layer toggles and keyboard shortcuts passed with no
  JavaScript errors.

These are checks of the standalone viewer tool, not a claim about main-simulator
regressions or calibration.

## Known limits

- Single stationary radar, fixed fan geometry and a scripted clean air picture:
  no terrain, chaff, jammers, multi-radar fusion, operator designation or
  weapon-quality track classification.
- No raw IQ, pulse video, CFAR range bins or heat-map/noise texture; the plot
  renders dwell traces, detection measurements and filtered track symbols.
- Azimuth and range are projected top-down. Elevation is used by the kernels
  and is carried in the frame payload, but not drawn as a separate elevation
  pane.
- The loop restarts the scripted air picture after 90 simulated seconds.

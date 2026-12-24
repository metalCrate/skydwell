# Real-SimWorld IIR viewer

A standalone, non-invasive diagnostic display and headless test harness for the Gen 4 64×64
imaging-infrared seeker. It runs the actual multi-body `SimCore.SimWorld` using the
repository's canonical supersonic dual-regime **F-16A** airframe
(`calibration/f16a_supersonic/generated/f16a_supersonic.yaml`), **R-74M2** ordnance
(`configs/ordnance/r74m2.yaml`), and standard atmosphere (`configs/standard-atmosphere.yaml`).

No file under `SimCore`, `SimCli`, `SimTests`, `configs`, `Docs` or any other production
location is modified. Only the spectral flare and diagnostic DIRCM pod remain viewer-owned
synthetic fixtures.

## Run

From the repository root:

```powershell
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release -p:NuGetAudit=false
```

Open <http://127.0.0.1:5044/>. Use `--port <port>` to change the port.

*(Note: `-p:NuGetAudit=false` is only needed if NuGet flags the repo-pinned `YamlDotNet 16.3.0` advisory `NU1903` during restore.)*

### Headless-only mode

Pass `--headless` to guarantee deterministic execution without binding an HTTP listener or
requiring UI/browser assets (returns exit code `0` on pass, non-zero on failure):

```powershell
# Default headless run (same as --headless --smoke)
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless

# Deterministic headless validation of all real guided scenarios
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless --smoke

# Single named preset summary as JSON
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless --run ab_intercept

# Frame-by-frame seeker/flight/flare/DIRCM/thermal trace
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless --trace mil_flare_coast
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless --probe side on none turn_away

# All 72 combinations: 3 aspects × 2 throttle regimes (dry MIL 0.8 / AB 1.0) × 3 flare modes × 4 plane behaviours
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless --matrix

# Capability sweeps
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless --ablation tools/iir-viewer/ablation_512.csv
dotnet run --project tools/iir-viewer/IirViewer.csproj -c Release --no-build -- --headless --ablation-grid tools/iir-viewer/ablation_all_vs_none.csv
```

## F-16A + R-74M2 unification summary

- **Assets (`ViewerAssets.cs`):** Loads and bakes `f16a_supersonic.yaml`, `r74m2.yaml`, and
  `standard-atmosphere.yaml` via `SimCli.ConfigBaker.Bake`. Capability-mask counterfactuals
  override `ir_seeker.capability_preset` with `ir_seeker.iir_capabilities` in memory without
  mutating production YAML files. `IirViewer.csproj` also copies these three configs beside
  the output binary so headless runs work from any directory.
- **Dual-regime thermal coupling:** Target `afterburner=off` commands `ThrottleLin = 0.8`
  (`mil_throttle`, `DryPowerFrac = 1.0`, `AbPowerFrac = 0.0`, no plume); `afterburner=on`
  commands `ThrottleLin = 1.0` (`AbPowerFrac = 1.0`). Both flow through `SimWorld.EoIr.cs`'s
  `EnginePowerDriven` path.
- **FBW pilot commands:** Because `f16a_supersonic.yaml` uses `control.mode: fbw`
  (`9 g / -3 g`), `Straight` commands `PitchLin = 0.0` (+1 g level) and maneuvering modes
  command positive `PitchLin = +0.35` (~3.8–4.1 g pull).
- **60 Hz seeker + live battery expiry:** `TicksPerDisplayFrame` is `2` (60 Hz at 120 Hz tick
  rate) to match R-74M2's `fpa_update_hz: 60.0`. `IirWorldSim` listens for
  `EventCode.BatteryExpired` and surfaces `batteryExpired` / `flightTimeS` in headless and JSON
  telemetry.
- **Refreshed 144-case builder-grid ablation (`ablation_all_vs_none.csv`, post-`d683201`):**
  - `all` (mask `127`, `AdvancedMultiBlobDualBand`): **30/72 hits**, 22 `Miss_OnTarget`,
    9 `Miss_FlareSeduced`, 11 `Miss_LostTrack` (`75.714%` target-directed frames, `10.890%`
    flare-directed frames, `37/72` NCC coast).
  - `none` (mask `0`): **29/72 hits**, 28 `Miss_OnTarget`, 14 `Miss_FlareSeduced`,
    1 `Miss_LostTrack` (`81.082%` target-directed frames, `13.641%` flare-directed frames,
    `0/72` NCC coast).
  - Verified with `python tools/iir-viewer/verify_ablation.py tools/iir-viewer/ablation_all_vs_none.csv` (`PASS`).
- **Refreshed 512-run capability sweep (`ablation_512.csv`, post-`d683201`):**
  - `ab_intercept`: `128/128`, `ab_flare_salvo`: `128/128`, `mil_flare_coast`: `96/128`,
    `dircm_glare`: `128/128` (**480/512** total in `78.96 s`).

The 64x64/128x128 thermal display and its centroid marker are rotated 180 degrees from the raw sensor buffer for presentation. The viewer's world pose uses +Z up while the seeker frame is indexed in sensor/FRD coordinates; drawing it unrotated puts a physically lower target above the crosshair and mirrors its lateral offset. The rotation is display-only: guidance, tracking, diagnostics and truth metrics still consume the unmodified SimCore frame. A physical check at side aspect, t=0.3 s: the target is left and slightly below the missile (bearing dot physical right=-0.0253, dot physical up=-0.00087), raw centroid is (U=32.244 right, V=31.229 up), and the displayed marker at ((63-32.244+0.5)*8, (63-31.229+0.5)*8) is left and below centre.

## What is real, and what the viewer owns

Every displayed pixel is copied from the actual `SimWorld`-owned `CpuIirRasterizer` after
`SimWorld.AdvanceSteps`. There is no second rasterizer, analytic target track or hand-written
proportional-navigation loop.

Production `SimCore` methods exercised by each display step:

| System | Actual method / state |
|---|---|
| Seeker and tracker | `SimWorld.AdvanceSteps` → `IrSeekerKernel.Evaluate` → `Gen4IirKernel.Evaluate` → `CpuIirRasterizer.Rasterize`; includes current halo, spectral, track-slot, NCC and coast hardening |
| Own-ship navigation | `HybridGncKernel.StepNavState` with installed `ImuIns`, `VerticalReference`, `RollRateDamper`; GNSS is not installed in this fixture |
| Guidance | `OrdnanceDynamics.StepGuided` with the missile's `DigitalHybridGnc` 4-channel bank, PN/APN, fin/TVC actuator model, aerodynamic control and induced drag |
| Closure / t_go | Seeker-published `InsOrOpticalExpansion` or `NominalConstant` only; displayed from `IrSeekerDiagnostics`, never injected from target truth |
| Fuze / lethality | `TerminalLethality.Evaluate` through `SimWorld.ResolveMultiBodyFuzesAndLethality`; shown as real `FuzeTriggered` and `EntityDestroyed` events |
| Flares | `SimWorld.DispenseFlare` with a baked spectral flare; ballistic motion, burning and additive emission come from the world |
| DIRCM | `SetDircmCue` → `DircmKernel.Evaluate` → `DircmBeam` → `DircmKernel.EvaluateReceiverLink` inside the seeker's FPA frame |

The viewer supplies only:

- Synthetic fixture YAML (a standard atmosphere, a generic airframe in separate afterburner
  and military-power thermal variants, a guided Gen4 IIR missile, a spectral flare and a
  DIRCM pod), baked at runtime with the existing public `SimCli.ConfigBaker.Bake`.
- Initial positions, velocities and headings, target throttle, capability mask selection,
  the target's autopilot inputs and the flare dispense schedule (when to call the real
  `DispenseFlare`, how many rounds, train length and ejection velocity). The DIRCM cue/release
  timing is also a viewer choice. These are scenario drivers, not production models.
- A 120 Hz world tick cadence with one display frame every four ticks (30 Hz FPA cadence),
  HTTP transport, JSON telemetry and the HTML canvas renderer.
- The synthetic firing platform and cue aim are viewer scenario choices, not a claim about
  any real aircraft, missile, flare or DIRCM system.

### Read-only frame bridge

`SimWorld` exposes public seeker state and diagnostics but no public last-frame pixel
getter. After each real step the viewer reads the private world-owned rasterizer reference
with reflection and calls its public `CopyLastFrameTo`. This is read-only: it does not
replace, rerender, advance or mutate the world. All other telemetry comes from public
`SimWorld` methods (`TryGetIrSeekerState`, `TryGetOrdnanceState`, `TryGetAirframeState`,
`TryGetHybridGncEstimate`, `TryGetOrdnanceNavState`, `TryGetBallisticState`,
`TryGetDircmBeam`). If a public frame API is added later, only that bridge needs replacing.

## Modular engagement builder

The **Engagement Builder** in the live page composes a fresh scenario from independent
controls. Changing any control resets the world through the same real bake/initialise path.
The missile is launched from `(0, 0, 5000)` m heading `+X` at 300 m/s; target throttle is 0.85
in every variant; the warhead keeps its 0.2 s arming delay and real 12 m proximity/fuze
logic. The timeline is deterministic (seed 1234), so replaying the same build is repeatable.

| Control | Values | What is actually driven |
|---|---|---|
| **Start aspect** | `rear`, `front`, `side` | Target start position/velocity and body heading relative to the missile |
| **Afterburner** | off/on | Selects the dry MIL-power or afterburning synthetic airframe thermal template; the real world builds its radiant scene from that template. This is a thermal-signature toggle, not an extra thrust command. |
| **Flare mode** | `none`, `bursts`, `interval` | Viewer-owned scheduling around real `DispenseFlare` rounds; motion, burn, radiometry and seeker response remain in `SimWorld` |
| **Plane behaviour** | `straight`, `turn_away`, `turn_toward`, `roll_pitch` | Viewer-owned control laws writing real `PlayerInput` roll/pitch/throttle; `FlightDynamics.Step` integrates the resulting airframe motion. Turn-away banks away from the live missile bearing and turn-toward banks into it; both pull with pitch −0.30 while banked. Constant roll+pitch defense now uses roll +0.066 and pitch −0.35. |
| **DIRCM test pod** | unchecked/checked | Optional diagnostic pod, cue timing and real beam as described below |

### Start aspects and energy

**Latest Mach update (supersedes the 220/300 m/s figures and outcome measurements below):**
using the local 5 km standard-atmosphere speed of sound ~320.55 m/s, every target aspect now
starts at **Mach 1.5 = 480.825 m/s** and the missile starts at **Mach 2.5 = 801.375 m/s**.
Earlier geometry, timing, hit-rate and ablation measurements in this document were collected
before this Mach change and were not rerun for the quick update.

All three aspects now use the same 220 m/s target speed. Launch geometry was moved much
farther out so the missile has a longer guided flight instead of arriving during its initial
powered acceleration:

| Aspect | Target start and initial velocity | Initial target heading | Time range of straight/no-flare hits | Missile speed at those hits |
|---|---|---|---|---|
| Rear | `(6000, 0, 5000)` m, `(+220, 0, 0)` m/s | `+X` | about 10.0 s | about 792 m/s |
| Front | `(6000, 0, 5000)` m, `(-220, 0, 0)` m/s | `-X` | about 6.5 s | about 887 m/s |
| Side | `(4000, 0, 5000)` m, `(0, +220, 0)` m/s | `+Y` | about 6.0 s | about 862–875 m/s |

Previously rear/front began at 1.5 km and side at 1.8 km; rear hits occurred around 3.8 s with
the missile still near 850 m/s (roughly 913 m/s with the revised skin geometry below).
The rear now flies about 2.6× longer and its powered-flight terminal speed is about 13% lower
than that same-geometry short baseline, or about 7% below the earlier viewer's ~850 m/s.
Side intercepts also occur later. **This is not a low-energy missile:** across all 29 hits in
the 54-run matrix the missile was still doing 786–887 m/s. In particular, the longer
head-on shot stays under power longer and arrives faster than a short head-on snapshot; the
motor/drag fixture was not altered. Increasing range alone only modestly bleeds this
synthetic motor's energy because its 4 s, 12 kN boost dominates, especially head-on.

The 4 km side range with the revised fighter-sized skin signature again lets all 18 side
combinations acquire at the same 220 m/s speed as rear/front; no aspect-specific target speed
fudge is used.

### Thermal appearance: realistic cool skin, not painted-on heat

The synthetic airframe's emission is computed by the real thermal-signature model. At the
5 km / 220 m/s condition the standard atmosphere is 255.7 K, Mach is about 0.68 and
turbulent recovery heating puts the skin near **277 K**. The initial default template used
the generic profile's 12 m² planform / 3 m² rear projection, thin emissivity 0.85 and
recovery 0.88: only **1.98 W/sr** MWIR continuum from a rear-view skin disk, while the dry
nozzle was about 215 W/sr and the afterburning nozzle about 1560 W/sr. In the emission-only
MWIR scene that small area was overwhelmed by the warm background and AGC when hot exhaust
or flares entered the frame, so the isolated dark skin primitive looked like a black hole.

The viewer-owned fighter-sized fixture now uses a roughly F-16-sized exposed skin geometry
and finish: 40 m² planform, 8 m² rear projection, emissivity 0.92 and recovery factor 0.90.
These are viewer fixture values, not production asset edits. The same real model gives
**277.2 K** and **5.88 W/sr** MWIR continuum at the first frame, about 3× the old skin
signal, with a much larger silhouette that now surrounds and frames the hot nozzle instead
of appearing as a tiny detached black dot. Both dry and afterburner variants use the same
skin physics; afterburner changes the nozzle/plume, not the whole airframe temperature.

The skin is still a **dark silhouette**, not a glowing gray fuselage. That is physically
consistent here: at ~277 K its MWIR emission is far below the nozzle/plume and below the
synthetic warm-background radiance, especially after AGC compresses around a saturated
afterburner or flare. At 0.31 km rear-aspect the dry skin pixels were ~0.77e-6 versus a
~3.31e-6 background median; with afterburner the AGC-scaled values were ~1.35e-7 versus
~6.55e-7. In images the body is visible as a dark round airframe silhouette around the bright
engine/bloom, with the dry case showing the edge most clearly. Making the whole skin glow
would require injecting temperature not supported by the real recovery-heating model, so
that was deliberately not done. The 3D isometric FBX remains separately illuminated and
clearly shows the aircraft shape and attitude.

### Flare modes

Flares are always real spectral flare entities dispensed with `SimWorld.DispenseFlare`; they
burn for the baked 4.5 s lifetime and are drawn from their actual world positions/burn values.
Only the release schedule and ejection command are viewer-owned:

| Mode | Trigger | Release pattern |
|---|---|---|
| None | — | No flares are commanded |
| Couple of bursts | Rear/front: live range ≤ 600 m. Side: 0.8 s after first lock | Two bursts 0.45 s apart, four flares per burst, each in a 0.06 s train. Each burst is one arm of a symmetric downward-opening V (`∧`) with 24 m/s ejection magnitude: first `(X=0, Y=+16.97, Z=-16.97)` m/s, second `(X=0, Y=-16.97, Z=-16.97)` m/s in body axes. Eight rounds total if the engagement lasts that long. Still a late close-range reaction. |
| Constant at interval | **Tick 0**, immediately on reset — all aspects, any range/lock state | One real flare every 0.5 s from t=0, alternating the two downward/outward arms of the V with 30 m/s ejection magnitude: `(X=0, Y=+21.21, Z=-21.21)` then `(X=0, Y=-21.21, Z=-21.21)` m/s in body axes, up to 20 releases. The sequence stops at impact; the 20-round cap is reached at t=9.5 s if the engagement continues. |

Both arms are 45° outward from straight down (90° included angle). The ejection vector has
**zero body-X component: no extra forward velocity is added**. The real `DispenseFlare`
implementation still initialises each flare with the parent aircraft's inherited velocity,
as it physically does for any released store; it does not cancel that flight velocity.
At t=0.7 s in the rear ConstantInterval check, the first two rounds were at target-relative
lateral offsets about `+15.0 m` and `-4.5 m`, both below the aircraft (`-11.5 m` and `-4.7 m`
vertical relative offsets), confirming opposite downward V arms rather than the old
lateral-only pattern.

`flareState.firstReleaseS` reports when the first real dispense command occurred. In the
final rear/afterburner-on ConstantInterval Straight run the first command is exactly
`0.000 s`; the first rendered trace frame already contains one real flare, and all 20 rounds
are dispensed before the 10.033 s intercept. A side/afterburner-on intercept at 5.967 s has
dispensed 12 rounds (t=0 through t=5.5 s). Expired flares still count in total dispensed but
not in active scene flares.

### Plane behaviours (viewer-owned autopilot, real flight response)

The synthetic airframe is **not** trimmed hands-off: with only throttle it steadily pitches
nose-down. All three behaviours therefore send pitch/roll commands every 120 Hz tick; none
sets a pose or velocity directly. `FlightDynamics.Step` remains the only integrator.

- **Straight** — a viewer-owned stability-augmentation law uses the real elevator/aileron
  inputs to hold wings level and the nose near the horizon (plus 0.85 throttle). In probes
  the stabilized nose stayed within roughly 1° of level while the body vented some altitude;
  this is active stabilization of a generic bare airframe, not production flight-control law.
- **Turn away from missile** — computes the away bearing from live target minus missile
  positions, banks toward that side using a roll-attitude/rate loop, holds about ±60° bank,
  and applies a pitch pull plus pitch stabilization. Rear-aspect target is already flying
  away, so it stays near wings-level and closely matches Straight. Front and side targets bank
  and curve away. For side, positive bank +60° rotates the nose from `+Y` toward `+X` away
  from the missile; roll rate settles near zero as the bank is held.
- **Constant roll + pitch defense** — latest setting applies `RollLin=+0.066`
  (`0.20 × 0.33`) and `PitchLin=-0.35`, `YawLin=0`.
  For history, roll 0.85 gave ~600–700°/s rotation, 0.40 gave ~275–324°/s, and a probe at
  0.20 with pitch −0.25 peaked at 2.82 rad/s (~162°/s). The 0.066 / −0.35 combination is the
  requested final input change and was rebuilt without rerunning tests or the large sweeps.

The page displays the actual `PlayerInput` P/R/Y sent to the airframe, the real body rates,
and the target's actual bank/pitch/heading derived from `FlightState.BodyToWorld`.

### HTTP control keys and quick presets

`GET /api/control` accepts `aspect=rear|front|side`, `afterburner=0|1`, `flares=none|bursts|interval`,
`behavior=straight|turn_away|turn_toward|roll_pitch`, and optional `dircm=0|1`; invalid values are ignored.
`GET /api/health` lists the choices. Setting any of these marks the build `custom`. Preset IDs
remain as quick API/CLI/smoke bundles and reuse the same options:

| ID | Options | Observed outcome with final geometry |
|---|---|---|
| `ab_intercept` | Rear, AB on, no flares, Straight | Real guided intercept at 10.033 s, 5.71 m sampled CPA, terminal missile speed ~792 m/s |
| `ab_flare_salvo` | Rear, AB on, CoupleBursts, Straight | Still hits at 10.033 s, 5.71 m; two real bursts total eight rounds, all eight still active in the scene at impact |
| `mil_flare_coast` | Rear, AB off, CoupleBursts, **Constant roll+pitch defense** | Dry target + close bursts + gentle defense; real NCC inertial coast occurs, but with roll 0.20 the target survives at 12 s (12.56 m minimum sampled range, just outside the 12 m fuze radius). The mapping was changed because dry straight with late bursts no longer exercises NCC coast at this range. |
| `dircm_glare` | Rear, AB on, no flares, Straight, DIRCM pod | Pod at `(1200, 30, 5000)` m, real 1000 W mount, cued after initial lock for three rendered saturation-coast frames then released; saturation/AGC coast occurs, seeker reacquires, real hit at 10.033 s / 5.71 m |

The old analytic `defensive_evade`, `closing_jet` and `cloud_edge` presets remain removed.
The modular behaviours above are not revivals of those canned trajectories: they change
only real control inputs and real flare commands, and every frame/phase/coast/hit is produced
by `SimWorld`.

## Optional FBX isometric models

The actual simulated positions/velocities drive two low-poly FBX meshes using locally
vendored Three.js and its `FBXLoader`; no CDN or network access is needed at runtime.

- Shared source meshes: `assets/models/f16_test0.fbx` and `assets/models/r77_test0.fbx`,
  copied unchanged from the supplied Downloads files (SHA-256 preserved).
- The export settings supplied with them: scale 1.00, apply scalings All Local, forward
  `-Z`, up `Y`, apply unit and use space transform enabled, near real-world size.
- Measured by the loader: F-16 is one mesh, 628 triangles, raw bounds about
  `11.81 × 3.66 × 16.52 m`; R-77 is one mesh, 92 triangles, raw bounds about
  `2.20 × 2.20 × 6.00 m`. Both parse and render; no animation is played.
- Each mesh gets a viewer-generated neutral metal `MeshMatcapMaterial` with flat shading
  (cool blue-grey for the target, warm titanium/brass for the missile). FBX materials are
  ignored/replaced.
- The viewer centres each mesh, normalises source centimetres to metres and draws both at
  the same **×20.5 display exaggeration**. Positions, relative spacing and orientation
  remain the actual simulation state in metres; only mesh size is exaggerated because at
  true size a ~16 m jet is only a few pixels in a kilometre-scale orthographic view.
- The orthographic camera now follows the live engagement and widens its frustum to fit the
  projected target, missile, active flares and optional pod, with a minimum close-up framing.
  This fixes the target F-16 being outside the old fixed 1.5 km-era view after launch ranges
  moved to 4–6 km. The ground reference grid follows the same midpoint in 150 m steps.
- Pivots follow each body's actual `BodyToWorld` attitude (forward and up vectors from the
  real flight/ordnance state), not just its velocity vector. The export's local `-Z` forward
  and `+Y` up are mapped onto those basis vectors, so the F-16 mesh visibly rolls, pitches
  and yaws with `FlightDynamics`, and the R-77 with its own attitude. Meshes are static:
  there is no control-surface/rudder animation.
- The WebGL layer also draws the real world-space reference grid, active flares,
  DIRCM pod/beam, seeker LOS ray and fuze splash. If WebGL or either FBX fails to load,
  the footer reports the exact error in red and the original 2D isometric renderer remains
  active automatically.

The viewer serves only the copied meshes and local vendor modules. Three.js is MIT-licensed;
its licence is retained at `tools/iir-viewer/vendor/three/LICENSE`.

Capability checkboxes are real counterfactuals too: changing a bit and resetting bakes a new
viewer-owned missile fixture with `ir_seeker.iir_capabilities` set exactly to that mask. On
the rear dry target with couple bursts, removing `InsTerminalCoast` removes the actual
live-ImuIns coast: no NCC coast flag occurs, no fuze occurs, and the missile misses (minimum
sampled range 23.01 m, outside the 12 m fuze radius, still flying at the 12 s timeout).
Production defaults/assets are unchanged.

## Display semantics

- Main canvas: actual post-noise/post-clamp MWIR FPA frame from the world-owned rasterizer.
  Log/linear stretch, colormap and optional 64→128 bilinear upsample are display-only.
  Locked/coasting box uses the actual seeker centroid diagnostics.
- Telemetry: actual seeker telemetry plus real `OrdnanceGuidanceState`, `HybridGncEstimate`
  and `OrdnanceNavState`. `bearing-only` means the Gen4 angle/rate primary supplies no
  Cartesian range prior, so the hybrid EKF reports `Valid=true` with zero range-bearing
  fused channels; this is not a missing display field.
- Isometric view: viewer renderer of actual `SimWorld` positions, velocities and attitudes. Dashed line is
  the seeker's blind `LosDirWorld`; red square/line is the actual DIRCM pod and emitted beam
  geometry. Flare dots are actual active ballistic states.
- Fuze badge reports the real event/reason and the minimum sampled live missile-target range.
  `TerminalLethality`'s internal swept CPA/deposited energy is not exposed as public world
  telemetry, so the display does not fabricate either value.

## Verified local smoke evidence

Final revised build (`--smoke`, 0 warnings/0 errors):

| Scenario | Fuze | Target destroyed | Min sampled range | End time | Real coast observed |
|---|---:|---:|---:|---:|---|
| `ab_intercept` | yes | yes | 5.71 m | 10.033 s | none; baseline terminal missile speed about 792 m/s |
| `ab_flare_salvo` | yes | yes | 5.71 m | 10.033 s | none; eight real flares retained in scene at impact |
| `mil_flare_coast` | no | no | 12.56 m | 12.000 s | real NCC inertial coast observed; with roll 0.20 the dry defended target survives just outside the fuze radius |
| `dircm_glare` | yes | yes | 5.71 m | 10.033 s | real saturation coast for three rendered FPA frames, reacquired Locked |

Counterfactual on that same `mil_flare_coast` build with `InsTerminalCoast` off: no fuze,
target not destroyed, no NCC coast, minimum sampled range 13.40 m, still flying at 12.000 s.
Removing `InsTerminalCoast` removes the real NCC coast; the exact kill
count also depends on capability mask (see ablation below).

Additional option assertions from the same `--smoke` run:

`--probe` traces also report the live thermal profile and `RadiantPrimitive` intensities read
from the world after a rendered frame.

- Front aspect, AB on, no flares: Straight hits at 5.85 m (real NCC coast observed); the
  gentle **0.20 roll** + pitch defense **misses** at 14.27 m minimum sampled range, still
  flying at 12.000 s. The rear defended check peaks at 2.82 rad/s (~162°/s) and is hit at
  6.32 m / 10.017 s.
- Side aspect, AB on, no flares, Turn away: real lock, hit at 8.20 m, 6.242 s.
- Rear aspect, AB on, ConstantInterval, Straight: first real dispense at **0.000 s**, all
  **20** rounds released before impact, hit at 5.71 m, 10.033 s, terminal missile speed
  792.0 m/s. The final rendered frame has eight active flares because earlier ones expired.

The matrix, ablation and smoke outcome tables below predate the final V-ejection vectors,
roll reduction to 0.066 and pitch max-out; they were not regenerated for those requested
ejection/autopilot-only tweaks.

Release `--matrix` sweep before the V-ejection tweak: 54 real SimWorld runs completed in about 3.7 s.
52/54 acquired and resolved at least once; the two non-acquisitions are the dry
front-aspect Turn away cases (no flares, and with late bursts), which break before the seeker
resolves them. 29/54 intercepted/destroyed and 36/54 dispensed at least one flare. Real NCC
coast was observed in 20 runs. Hit counts by
dimension (not a claim of statistical significance, just deterministic model behavior):

| Slice | Hits |
|---|---|
| Aspect | rear 13/18, front 4/18, side 12/18 |
| Afterburner | off 9/27, on 20/27 |
| Flare mode | none 14/18, bursts 9/18, interval 6/18 |
| Behaviour | straight 12/18, turn away 8/18, constant roll+pitch 9/18 |

The responses are intentionally coupled through the real world: flares can be ignored,
mislead guidance or still result in a hit; afterburner on is not uniformly worse for the
target (its brighter signature also changes how/when the seeker and flare logic resolve);
roll+pitch defense is not always successful. Rear Turn away is practically identical to
Straight because the target already flies away from the missile. Some outcomes are
counterintuitive: early constant flares overwhelm several dry/AB setups yet the afterburning
rear target still gets hit; a dry rear target with bursts and the gentle 0.20-roll defense
misses at 12.56 m while still exercising real NCC coast. These are observed outcomes, not
scripted wins/losses.

Actual `--ablation` sweep on the four modular quick presets: 512 real-world runs completed in
39.83 s. Fuze/destroyed counts were `ab_intercept` 128/128, `ab_flare_salvo` 128/128,
`mil_flare_coast` 23/128 and `dircm_glare` 128/128 (407/512 total); the generated CSV parses as
512 rows × 10 columns.

### Current builder-grid ablation: all IIR vs none

`dotnet .../IirViewer.dll --ablation-grid tools/iir-viewer/ablation_all_vs_none.csv` runs the
Mach 1.5 target / Mach 2.5 missile setup across 144 combinations:
3 aspects × 2 afterburner states × 3 flare modes × 4 movements × 2 capability states.
Capability `all` is all seven defined bits (mask 127), `none` is mask 0. The 33-column CSV
contains 144 data rows. With the one-sided spectral gate and truth-classified telemetry below,
the final headless rerun reports:

| Capability | Hit | Miss on target | Miss—flare-seduced | Miss—lost track | Target-directed frames | Flare-directed frames |
|---|---:|---:|---:|---:|---:|---:|
| All IIR | 10/72 | 23/72 | 17/72 | 22/72 | 5290/10845 (48.8%) | 2007/10845 (18.5%) |
| None | 10/72 | 28/72 | 22/72 | 12/72 | 6068/10931 (55.5%) | 2305/10931 (21.1%) |

Hit counts by aspect are rear 10/10, front 0/0, side 0/0 for all/none; hits by movement are
straight 5/5, turn away 5/5, turn toward 0/0 and roll+pitch 0/0. Enabling all capability bits
does not improve hit count in this synthetic scenario. The two front-aspect straight interval
hits previously reported for all capabilities came from the symmetric spectral window rejecting
high-ratio flare components; with the physical one-sided rule those runs are classified as
flare-seduced misses. The target fixture is still the untrimmed synthetic 1000 kg airframe, so
the aircraft load columns remain fixture diagnostics and not a fighter envelope. See
`Docs/design/IIR_DUAL_BAND_SPECTRAL_GATE.md` for the gate rule.

Validate schema, unique combinations, frame partitions, fractions, CPA ordering and outcome
labels with `python tools/iir-viewer/verify_ablation.py tools/iir-viewer/ablation_all_vs_none.csv`.

Per-run truth-classified telemetry in that CSV (replacing the former single-tick
`missile_locked_at_5s` column):

- **Sampling and CPA.** `rendered_frames` counts only rasterized 64x64 frames observed while
  both vehicles are alive, and only at or before `cpa_time_s`. CPA is the tick of minimum
  centre range over the live engagement (`min_range_m`); for a fuze hit it is the fuze tick.
  `sim_time_s` is when the run ended, including post-CPA flight on misses. Unrendered ticks
  contribute no tracking samples.
- **Truth classification (diagnostic only).** The world converts the missile attitude and
  `GimbalDirBody` into a physical boresight bearing and compares it with the true aircraft
  bearing and the nearest active flare bearing. A rendered frame is trackable only when the
  seeker is `Locked` or `Coasting`, has tone, and `BlobMissFrames == 0`. If the aircraft is
  within 1.5 degrees and no closer flare is also within 1.5 degrees, the frame is
  target-directed; if the nearest flare is within 1.5 degrees and closer than the aircraft,
  it is flare-directed; otherwise it is untracked. Ties count as target. This truth is never
  fed to the seeker.
- **Fractions.** `target_track_fraction = target_track_frames / rendered_frames` and
  `flare_lock_fraction = flare_lock_frames / rendered_frames`; the two classes are exclusive.
  `untracked_frames` is the remainder and `miss_memory_frames` is its subset of rendered
  frames excluded because a miss-memory prediction was still labelled `Locked`/`Coasting`.
- **Miss cause labels.** `outcome` is `Hit` when the aircraft is destroyed. Otherwise it is
  `Miss_FlareSeduced` when flare-directed frames exceed target-directed frames and are at
  least 25% of rendered pre-CPA frames; `Miss_OnTarget` when target-directed frames are at
  least 50%; and `Miss_LostTrack` otherwise. These are diagnostic thresholds, not a claim of
  causal certainty for overlapping flares.
- **Loads.** `max_missile_g_load` and `max_plane_g_load`: maximum **total proper acceleration**
  magnitude / `g0` (9.80665 m/s²) over the whole run, from consecutive real state velocities
  minus gravity, i.e. net non-gravitational force per mass. It includes thrust and drag, not
  only steering lift. `max_missile_lateral_g_load` and `max_plane_normal_g_load` are the body
  lateral (`Y,Z`) and normal (`Z`) components of that same measured proper acceleration.
  Missile total peaks: 50.3 g side/AB off/no flares/turn toward/none; 29.0 g highest with all
  caps at front/AB on/bursts/turn away. Plane total peaks at about 40.6 g; normal component
  peaks at 39.8 g. These very high values reflect the viewer's synthetic 1000 kg airframe
  fixture and aggressive commands at Mach 1.5, not a production fighter envelope.

Build: Release, 0 warnings, 0 errors. HTTP endpoint checked on loopback with real frame,
attitude, guidance, flare and DIRCM telemetry. Headless Microsoft Edge (software WebGL)
rendered the revised page. The footer confirmed `FBX + matcap live`. Rear-aspect dry and
afterburner-on frames near 0.31 km showed the enlarged dark skin silhouette framing the hot
nozzle/bloom; both custom builders reported AB off/on correctly in the UI. These screenshots
are local verification artifacts, not committed assets.

## Files

| File | Role |
|---|---|
| `IirViewer.csproj` | Standalone .NET 8 executable; references `SimCore` and `SimCli`, copies UI to output |
| `Program.cs` | Loopback HTTP server, CLI options, real-world smoke and ablation runners |
| `IirWorldSim.cs` | Thin viewer harness around actual multi-body `SimWorld` and telemetry DTO |
| `ViewerAssets.cs` | Viewer-owned synthetic YAML fixtures baked by existing public `ConfigBaker` |
| `index.html` | Self-contained canvas UI and developer telemetry |
| `vendor/three/` | Local MIT Three.js r188 runtime, FBXLoader and its two small dependencies |
| `../../assets/models/` | Shared root low-poly FBX inputs; the build copies them beside the viewer |

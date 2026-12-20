---
title: "Phase 4D-2 — Cross-Domain Fusion (BearingTrack, Blind Triangulation, Fast CI), Zero-Rewind OOSM, Era-Gated Datalinks & Cued Radar Baskets"
status: current
last_verified: "2026-12-20"
sources:
  - "Docs/design/PHASE_4_EOIR_ARCHITECTURE.md"
  - "Docs/Reports/EOIR_GUARDRAILS.md"
  - "Docs/Reports/EOIR_SPECIF_03.md"
  - "Docs/CONTRACTS.md"
  - "Docs/SENSOR_SCHEMA.md"
---

# Phase 4D-2 — Cross-Domain Fusion (`BearingTrack`, Blind Triangulation, Fast CI), Zero-Rewind OOSM, Era-Gated Datalinks & Cued Radar Baskets

Status: current

## Objective and scope

Implement the second and final half of Slice 4D on top of verified Phase 4D-1 (`main@581a8ac`), completing Phase 4's cross-domain multisensor tracking, fusion, cueing, and tactical datalink architecture per `Docs/Reports/EOIR_SPECIF_03.md`:
1. **Isolated 4-state `BearingTrack` pool & 4 mandatory promotion gates** (plus opt-in modern Gen 4 own-ship passive ranging).
2. **Blind 3-pass multi-ship triangulation & ghost ambiguity preservation** (`TentativeGhostAmbiguous`).
3. **Scale-invariant Fast Covariance Intersection (Fast CI)** with Cholesky regularization guard and `ContributorMask` + `LastFusedTick` cyclic rumor-loop prevention.
4. **Zero-rewind Out-of-Sequence Measurement (OOSM) forward propagation** with exponential acceleration damping and maneuver covariance inflation.
5. **Era-gated tactical datalinks (`DatalinkPacketRing`)** covering WWII Voice GCI, Cold War Lazur-M / Link-4A, Link-16 (JTIDS/MIDS), and 5th-Gen directional MADL/IFDL with physical RF horizon, terrain LOS, antenna FOR, quantization, cadence/latency, and RWR/ESM detectability.
6. **Zero-spooky-action cross-domain sensor cueing** from `Track3D` or `BearingTrack` into `ApertureScheduler` `DwellRequest` baskets (`FullInstrumentedRange` when `!HasValidRange`).

## Non-negotiable architectural invariants

1. **Strict blindness & anti-cheat:**
   - Bearing-only detections (IRST without LRF, RWR/ESM, MAWS) **never** initialize a 3D Cartesian `TrackSlot` directly; they live strictly in the isolated 4-state `BearingTrack` pool (`HasValidRange == false`) until passing an explicit promotion gate.
   - 3-pass multi-ship triangulation matches strobes strictly by physical geometry and observable signature compatibility (domain/band/frequency/PRI) — zero `EntityHandle` or ground-truth target matching.
   - 2-ship coplanar $N \times N$ ghost ambiguity must be preserved as `TrackConfidence.TentativeGhostAmbiguous` (prohibited from weapons launch; eligible only for active radar verification cueing) unless observable angular-rate consistency ($|\mathbf{v}| \le 1200\text{ m/s}$) uniquely resolves it or a 3rd ship breaks the ambiguity.
   - Cued `ApertureScheduler` `DwellRequest` baskets consume strictly own-ship `Track3D` or `BearingTrack` state/covariance — never ground-truth target positions.
2. **Coordinate frames & horizon separation:**
   - World ENU (`+X` East, `+Y` North, `+Z` Up), azimuth CCW-from-`+X` (`Math.Atan2(rel.Y, rel.X)`), Body FRD (`+X` forward, `+Y` right, `+Z` down, positive elevation UP = `-losBody.Z`).
   - RF datalink propagation uses **`HorizonModel.RfFourThirds`** (`8,495,000 m`) + terrain heightfield LOS; EO/IR sensors continue using `HorizonModel.OpticalGeometric` (`6,371,000 m`).
3. **Zero allocations, finite-only fields & portable determinism:**
   - `0 B` / `0 Gen-0` per warmed tick across all new kernels and multi-body `SimWorld` ticks (`double`-precision `CovMatrix9`, `stackalloc double[81]`, fixed-slot pools).
   - Masked-out fields carry finite `0.0` (never `NaN`/`Infinity`).
   - All new mutable state (bearing-track pools, datalink packet rings, datalink states, cue baskets) is wired into `CopyMultiBodyTo`, `CloneForScratch`, `CaptureSnapshot`/`TryRestoreSnapshot`, `WriteMultiBodyHash`, and `#if SIM_INVARIANTS` (including strict SPD covariance sweeps).
4. **Backward compatibility:** Keep `configs/` `config-set-hash=0x0e611e8b752f5590` unchanged and preserve all existing Phase 1–4D-1 binary layouts and tests.

## 1. Isolated 4-state `BearingTrack` pool & promotion gates

Extend `SimCore/TrackerAndFusion.cs` (or companion `SimCore/BearingTrackPool.cs`) with a fixed-capacity `BearingTrack` pool separate from `TrackSlot[MaxTracks]`:

- **State vector & covariance:** 4-state world-ENU tangent-frame angular filter $\mathbf{x}_{\text{bo}} = [\psi, \theta, \dot{\psi}, \dot{\theta}]^T$ (decoupled from own-ship body roll/pitch) with symmetric positive-definite $4 \times 4$ covariance $\mathbf{P}_{\text{bo}}$ (`double`, Joseph-form update), `HasValidRange == false`, `MeasurementMask` (`Azimuth` for 1D RWR strobes; `Azimuth | Elevation` for 2D IRST/MAWS/3D-RWR), finite `0.0` in any masked range/elevation fields, domain/signature metadata (`SensorDomain`, `BandMask`, optional RF `FrequencyHz` / `PriS`), and `TrackConfidence` (`Nominal`, `TentativeGhostAmbiguous`).
- **Sequential bearing-only updates on already-promoted `Track3D`:** On an *existing* promoted `TrackSlot` (`HasValidRange == true`), passive $(\psi, \theta)$ updates (e.g., IRST coasting a radar track) apply sequential scalar Joseph-form updates using the orthogonal angular Jacobians $\mathbf{H}_\psi, \mathbf{H}_\theta$ so cross-range uncertainty contracts while radial range variance $\sigma_R^2 = \hat{\mathbf{u}}^T \mathbf{P} \hat{\mathbf{u}}$ stays intact.
- **Four mandatory promotion gates (`BearingTrack` → `Track3D`):**
  1. **Active Radar `Range`:** Own-ship active radar return with `MeasurementMask.Range`.
  2. **Active LRF `Range`:** Own-ship IRST LRF return with `MeasurementMask.Range` (non-occluded valid return).
  3. **Validated Multi-Ship Triangulation:** Passing all three guards: crossing angle $5^\circ \le \psi_{\text{cross}} \le 175^\circ$, position GDOP $\sigma_{\text{pos}} \le 0.25 \cdot \min(R_A, R_B)$, and epipolar skew statistic $\chi^2_\perp = d_\perp^2 / \sigma_\perp^2 \le 6.63$ ($\chi^2_{1, 0.99}$), with $R_A > 0, R_B > 0$.
  4. **Angularly Gated 3D Datalink Track:** Incoming 3D datalink track matching the bearing track within angular Mahalanobis distance $d_{\text{ang}}^2 \le \chi^2_{2, 0.99} = 9.21$.
- **Opt-in own-ship passive ranging (modern Gen 4 IRST/ESM only):** Single-ship promotion is permitted **only** when `SupportsOwnShipPassiveRanging == true` AND integrated own-ship cross-range displacement perpendicular to LOS satisfies $\Delta s_\perp \ge 1500\text{ m}$ over a coherent window with monotonic bearing curvature and finite positive range estimate. Explicitly disabled (`false`) by default for Cold War IRSTs and RWRs.

## 2. Blind 3-pass multi-ship triangulation & ghost ambiguity preservation

Implement a pure, zero-allocation deterministic solver (`TriangulationKernel` / `TriangulateStrobes`) over `ReadOnlySpan<BearingStrobeObservation>`:

1. **Pass 1 — Pairwise candidate generation:** For all strobe pairs $(i \in \text{Ship } A,\; j \in \text{Ship } B)$ with compatible domain/signature (RWR: $|f_i - f_j| \le 3\sigma_f$ and PRI match; IRST: overlapping band mask), solve the 2×2 skew-line CPA system for $(R_A, R_B)$, midpoint $\mathbf{p}_{ij}$, crossing angle $\psi_{ij}$, GDOP $\sigma_{\text{pos},ij} = \sqrt{(R_A \sigma_{\theta,A})^2 + (R_B \sigma_{\theta,B})^2} / \sin\psi_{ij}$, and epipolar skew $\chi^2_{\perp,ij} = d_{\perp,ij}^2 / \sigma_{\perp,ij}^2$. Discard if $R_A \le 0$, $R_B \le 0$, $\psi_{ij} \notin [5^\circ, 175^\circ]$, $\sigma_{\text{pos},ij} > 0.25 \cdot \min(R_A, R_B)$, or $\chi^2_{\perp,ij} > 6.63$.
2. **Pass 2 — 3rd-ship consensus scoring:** For each surviving candidate $\mathbf{p}_{ij}$, check whether a 3rd ship $C$ has a compatible strobe passing within angular Mahalanobis gate $\chi^2_2 \le 9.21$ of $\mathbf{p}_{ij}$ (promoting consensus candidates to `TrackConfidence.Nominal` and discarding unconfirmed ghosts).
3. **Pass 3 — 2-ship ambiguity preservation (anti-cheat):** When only 2 ships participate and any strobe participates in $\ge 2$ valid candidates with $\chi^2_\perp \le 6.63$ (coplanar $N \times N$ ghost grid):
   - Resolve 1-to-1 assignment **only** if observable angular-rate consistency ($\dot{\mathbf{u}}_A, \dot{\mathbf{u}}_B$) yields a unique physical velocity assignment with $|\mathbf{v}| \le 1200\text{ m/s}$ (reject any candidate requiring $|\mathbf{v}| > 1200\text{ m/s}$).
   - Otherwise, preserve ambiguity: emit all geometrically valid candidates with `TrackConfidence = TentativeGhostAmbiguous` (prohibited from weapons launch / fire-control track binding; eligible only for active radar verification cueing).

## 3. Scale-invariant Fast CI & cyclic rumor-loop prevention

Implement pure `double`-precision Fast Covariance Intersection (`CovMatrix9`, `stackalloc double[81]`, zero heap allocations):

- **Scale-invariant $\omega$:** Normalize both 9×9 (or 6×6 pos/vel subblock when acceleration is unmeasured) covariances by $\mathbf{S} = \operatorname{diag}(100, 100, 100, 20, 20, 20, 5, 5, 5)$ and compute:
  $$\omega = \operatorname{clamp}\!\left(\frac{\operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_2\mathbf{S}^{-1})}{\operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_1\mathbf{S}^{-1}) + \operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_2\mathbf{S}^{-1})},\; 0.05,\; 0.95\right)$$
- **Symmetry & Cholesky regularization guard:** Before inverting $\mathbf{P}_1$, $\mathbf{P}_2$, and $\mathbf{Y}_f = \omega \mathbf{P}_1^{-1} + (1-\omega)\mathbf{P}_2^{-1}$, enforce $\mathbf{P} \leftarrow \frac{1}{2}(\mathbf{P} + \mathbf{P}^T) + \epsilon \mathbf{S}^2$ ($\epsilon = 10^{-6}$) and invert via deterministic lower-triangular Cholesky (`LL^T`), verifying SPD under `#if SIM_INVARIANTS`.
- **Rumor-loop prevention:** Carry `ulong ContributorMask` (1 bit per participant) and `uint LastFusedTick` on `TrackSlot` and `DatalinkTrackPacket`. Skip fusion whenever `(incoming.ContributorMask & ~local.ContributorMask) == 0 && incoming.TimestampTick <= local.LastFusedTick`, preventing cyclic 3-node mesh echoes from collapsing covariance.

## 4. Zero-rewind OOSM forward propagation

When a datalink track packet timestamped at $t_m$ arrives at simulation time $t_k = t_m + \Delta t$ ($\Delta t > 0$):
1. **Stale discard cutoff:** Discard immediately if $\Delta t > \Delta t_{\max}$ (`6.0 s` for fighter tactical links; `15.0 s` for AWACS/GCI surveillance links).
2. **Forward propagation with exponential acceleration damping:** Propagate state with $\mathbf{F}_{\text{CV}}(\Delta t)$ and damped stale acceleration $\mathbf{a}_{\text{dl}} e^{-\Delta t / \tau_a}$ ($\tau_a = 2.0\text{ s}$, analytically integrated for position/velocity just like Phase 3D track extrapolation), and inflate covariance with maneuver process noise $\mathbf{Q}_{\text{man}}(\Delta t;\, q_{\text{man}})$ per ENU axis ($q_{\text{man}} = 625\text{ m}^2/\text{s}^5$):
   $$\mathbf{Q}_{\text{1D}}(\Delta t) = q_{\text{man}} \begin{bmatrix} \frac{\Delta t^4}{4} & \frac{\Delta t^3}{2} & \frac{\Delta t^2}{2} \\ \frac{\Delta t^3}{2} & \Delta t^2 & \Delta t \\ \frac{\Delta t^2}{2} & \Delta t & 1 \end{bmatrix}$$
3. **Fuse via Fast CI:** Feed $(\hat{\mathbf{x}}_{\text{dl}}(t_k \mid t_m), \mathbf{P}_{\text{dl}}(t_k \mid t_m))$ into Fast CI after the `ContributorMask` check so stale offboard tracks naturally weight $\omega \to 0.95$ against fresh onboard tracks while filling blind-spot dropouts seamlessly.

## 5. Era-gated tactical datalinks (`DatalinkPacketRing`)

Add `DatalinkKind : byte { None = 0, VoiceGciWw2 = 1, ColdWarGciLink4 = 2, Link16 = 3, MadlIfdl = 4 }`, `DatalinkSpec` / `DatalinkState`, fixed-capacity `DatalinkPacketRing` (sorted deterministically by `(DeliveryTick, SenderId)`), and optional standalone `SimDefRole.Datalink = 14` (or platform datalink config, keeping `configs/` untouched):

| `DatalinkKind` | Cadence / Latency | Quantization | Fire-Control 3D IMM Fusion? | Physical Propagation & FOR Gate | RWR/ESM Detectability |
| --- | --- | --- | --- | --- | --- |
| `VoiceGciWw2` | `15–30 s` / `10–25 s` | Coarse SA grid (`~500–2000 m`) | **NO** — quantized SA plot & manual cue only; **strictly excluded from 3D IMM & OOSM** | VHF/HF; terrain LOS for VHF | High omni ESM emission |
| `ColdWarGciLink4` | `1–4 s` / `0.5–1.5 s` | `~100–300 m` | **Steering / cueing vector only** (hub-and-spoke GCI/CIC, no peer-to-peer fighter mesh) | `4/3`-Earth RF + terrain LOS to GCI/CIC | High omni UHF/VHF emission |
| `Link16` | `0.5–12 s` / `0.2–2.0 s` | `15–50 m` | **YES** (OOSM + Fast CI + LOAL midcourse cueing + bearing strobe sharing) | `4/3`-Earth RF + terrain LOS (relay requires live relay node with LOS to both) | Moderate wideband omni emission |
| `MadlIfdl` | `0.1–0.5 s` / `0.05–0.2 s` | `1–5 m` | **YES** (high-rate OOSM + Fast CI + cooperative passive triangulation) | `4/3`-Earth RF + terrain LOS + **strict body-FRD directional antenna FOR check** | LPI narrow-beam (`2°–5°`), undetectable off-axis |

## 6. Zero-spooky-action cross-domain radar cueing (`DwellRequest` baskets)

Add a pure helper (`CrossDomainCueing.BuildDwellRequest` / `SimWorld` wiring) that converts an own-ship `Track3D` or `BearingTrack` into an `ApertureScheduler` `DwellRequest` (and range-gate descriptor `CueRangeGateM`):
- **Angular basket:** Project $\mathbf{P}_{pp}$ (for `Track3D`) or angular covariance (for `BearingTrack`) onto local azimuth/elevation tangent plane to get $\sigma_\psi, \sigma_\theta$, setting $\Delta\psi_{\text{cue}} = \max(\theta_{\text{3dB}}, 6\sigma_\psi)$ and $\Delta\theta_{\text{cue}} = \max(\theta_{\text{3dB}}, 6\sigma_\theta)$.
- **Range gate:**
  - If `HasValidRange == true` and `TrackConfidence != TentativeGhostAmbiguous`: narrow gate $R_{\text{gate}} = \hat{R} \pm 3\sqrt{\mathbf{H}_R \mathbf{P} \mathbf{H}_R^T}$.
  - If `HasValidRange == false` (single-ship IRST/RWR `BearingTrack`) or `TentativeGhostAmbiguous`: set `FullInstrumentedRange = true` ($R \in [R_{\min}, R_{\max}]$) inside the narrow angular basket.
- **Tactical result:** Tight IRST cue ($\sigma_\theta \approx 0.5\text{ mrad}$) commands a narrow single-beam radar verification dwell, while a coarse 1D RWR strobe ($\sigma_\psi \approx 5^\circ$, no elevation) commands a wide elevation-bar scan at full instrumented range.

## Exit gates and required tests

1. **`BearingTrack` isolation & 4 promotion gates:**
   - Single-ship IRST/RWR bearing-only detections stay strictly in `BearingTrack` (`HasValidRange == false`, `RangeM == 0.0`, zero `Track3D` creation, no range collapse).
   - Verify all 4 promotion gates individually (active Radar range, active LRF range, validated multi-ship triangulation, and angularly gated 3D datalink track with $d_{\text{ang}}^2 \le 9.21$, rejecting $> 9.21$).
   - Verify opt-in own-ship passive ranging promotes **only** when `SupportsOwnShipPassiveRanging == true` AND $\Delta s_\perp \ge 1500\text{ m}$ (blocked when `false` or $\Delta s_\perp < 1500\text{ m}$).
   - Verify bearing-only sequential Joseph-form updates on an *already-promoted* `Track3D` contract cross-range variance while preserving radial range variance $\sigma_R^2$.
2. **Blind 3-pass triangulation & ghost ambiguity:**
   - 2-ship coplanar 2-target ($2 \times 2 = 4$ intersections) scenario without unique velocity disambiguation preserves all valid candidates as `TentativeGhostAmbiguous` (blocking weapon launch/track binding, allowing active radar verification cueing).
   - Adding a 3rd ship breaks the ghost ambiguity and promotes only the 2 true targets to `TrackConfidence.Nominal`.
   - Rejects pairs violating $5^\circ \le \psi_{\text{cross}} \le 175^\circ$, $\sigma_{\text{pos}} > 0.25\min(R_A, R_B)$, $\chi^2_\perp > 6.63$, incompatible RWR freq/PRI, or $|\mathbf{v}| > 1200\text{ m/s}$.
3. **Scale-invariant Fast CI, Cholesky guard & cyclic 3-node rumor filter:**
   - Scale-invariant $\omega \in [0.05, 0.95]$ does not get swamped by position units vs. velocity/acceleration; fused covariance stays SPD under `#if SIM_INVARIANTS`.
   - Cyclic 3-node datalink mesh (`A -> B -> C -> A`) over 200+ ticks never collapses covariance (`ContributorMask` + `LastFusedTick` rumor filter blocks echo double-counting, proven against a naive-fusion control).
4. **Zero-rewind OOSM & era-gated `DatalinkPacketRing`:**
   - Stale cutoff discards packets with $\Delta t > 6.0\text{ s}$ (fighter) or $> 15.0\text{ s}$ (AWACS); delayed `2.5 s` Link-16 packet inflates $\mathbf{P}_{\text{dl}}$ via $\mathbf{Q}_{\text{man}}$ ($\omega \to 0.95$) so it does not drag a fresh onboard radar track off-target, while seamlessly filling a local track dropout.
   - Era gates: `VoiceGciWw2` never enters 3D IMM/OOSM; `ColdWarGciLink4` blocks peer-to-peer fighter mesh; `Link16` respects `4/3`-Earth RF horizon + terrain LOS + live relay; `MadlIfdl` enforces strict body-FRD directional antenna FOR and remains undetectable to off-axis RWR while omni `Link16` is detectable.
5. **Cross-domain cued `DwellRequest` baskets:**
   - Single-ship IRST `BearingTrack` (`HasValidRange == false`) generates a narrow angular basket (`6*sigma_theta`) with `FullInstrumentedRange == true`; 1D RWR strobe generates wide azimuth + full elevation search at `FullInstrumentedRange == true`; promoted `Track3D` (`HasValidRange == true`, `Nominal`) generates narrow range gate $\hat{R} \pm 3\sigma_R$.
6. **Determinism, zero allocations, snapshots, docs & independent review:**
   - `0 B` / `0 Gen-0` over 1,000 warmed multi-body `SimWorld` ticks with active IRST/RWR `BearingTrack`s, 3-ship datalink mesh, triangulation, OOSM + Fast CI, and cued radar dwells; bit-identical twin `ComputeStateHash` and `Clone`/`Snapshot` parity.
   - Update `Docs/CONTRACTS.md`, `Docs/SENSOR_SCHEMA.md`, and `Docs/design/PHASE_4_EOIR_ARCHITECTURE.md` in the same commit as code; keep `configs/` untouched (`config-set-hash=0x0e611e8b752f5590`).
   - Pass `dotnet format --verify-no-changes`, Release build (0/0), Release + `SimInvariants=true` runners, `verify-configs configs/`, and independent Moldarium review approved with zero open findings.

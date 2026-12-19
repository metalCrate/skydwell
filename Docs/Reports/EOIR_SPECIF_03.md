---
title: "Phase 4 cross-domain multi-sensor fusion, bearing-only tracking and tactical datalinks"
status: research-note
last_verified: "2026-12-19"
sources:
  - "EOIR_GUARDRAILS.md"
  - "../CONTRACTS.md"
  - "../SENSOR_SCHEMA.md"
---

# EOIR_SPECIF_03: Multisensor Tracking, Cross-Domain Fusion & Tactical Datalink Engineering Brief

**Target Architecture:** Skydwell Combat Flight Simulator (`SimCore/TrackerAndFusion.cs`, C# .NET 8, Deterministic 60–120 Hz Fixed-Step, Zero-Allocation CPU Path, `double` precision via `CovMatrix9` and `stackalloc double[81]`)  
**Baseline Filter:** Fixed-slot 9-state Constant Velocity / Constant Acceleration (CV/CA) Interacting Multiple Model (IMM) filter (`RadarTrackerKind`: `ImmKalman`, `AlphaBeta`, `RawBlip`) in local ENU Cartesian coordinates (`+X` East, `+Y` North, `+Z` Up):
$$\mathbf{x} = \begin{bmatrix} x & y & z & \dot{x} & \dot{y} & \dot{z} & \ddot{x} & \ddot{y} & \ddot{z} \end{bmatrix}^T \in \mathbb{R}^9, \quad \mathbf{P} \in \mathbb{R}^{9 \times 9}$$
**Primary Sources:** S. Blackman & R. Popoli (*Design and Analysis of Modern Tracking Systems*), Y. Bar-Shalom (*Multitarget-Multisensor Tracking*), D. L. Hall & J. Llinas (*Handbook of Multisensor Data Fusion*), Open Tactical Datalink Engineering Literature (Voice GCI, Lazur-M, Link-4A, Link-16 JTIDS/MIDS, MADL/IFDL).

---

## 1. Cross-Domain Measurement-to-Track & Track-to-Track Fusion

### 1.1 Unified Measurement Abstraction (`MeasurementMask`)

Live `SimCore/TrackerAndFusion.cs` and `SimCore/RfContracts.cs` already implement `RadarTrackerKind` (`ImmKalman`, `AlphaBeta`, `RawBlip`) and `MeasurementMask : byte` (`None = 0`, `Range = 1`, `Azimuth = 2`, `Elevation = 4`, `Doppler = 8`) over `double`-precision `DetectionMeasurement` / `RfDetection` structs. Masked-out fields carry **finite `0.0`** (never `float.NaN` or `Infinity`), paired with `MeasurementMask` and `HasValidRange` (`!IsAngleOnly` on `TrackSlot`) so unmeasured axes are omitted from the Kalman innovation $\mathbf{H}$ and $\mathbf{R}$. Offboard tactical datalink tracks arrive via fixed-slot `DatalinkPacketRing` track-to-track payloads (`Position3D`/`Velocity3D` state + `CovMatrix9`, finite-only `double`), rather than colliding with `MeasurementMask.Doppler`.

| Sensor Domain | `MeasurementMask` / Payload | Measurement Vector $\mathbf{z}$ | Typical Noise ($1\sigma$) |
| :--- | :--- | :--- | :--- |
| **3D Active Radar** (Pulse-Doppler) | `Range \| Azimuth \| Elevation \| Doppler` | $[R, \psi, \theta, f_d]^T$ ($\dot{R} = -\frac{1}{2} f_d \lambda$) | $\sigma_R \approx 15 - 50\text{ m}$, $\sigma_{\psi,\theta} \approx 2 - 10\text{ mrad}$, $\sigma_{\dot{R}} \approx 1 - 5\text{ m/s}$ |
| **IRST / EO Targeting Pod** | `Azimuth \| Elevation` (+ `Range` if LRF active) | $[\psi, \theta]^T$ (or $[R, \psi, \theta]^T$ with LRF) | $\sigma_{\psi,\theta} \approx 0.2 - 1.0\text{ mrad}$ |
| **RWR / ESM** (Interferometric) | `Azimuth` (or `Azimuth \| Elevation` on 3D arrays) | $[\psi]^T$ or $[\psi, \theta]^T$ | $\sigma_\psi \approx 17 - 175\text{ mrad}$ ($1^\circ - 10^\circ$) |
| **UV/IR MAWS & LWR** | `Azimuth \| Elevation` (MAWS) / `Azimuth` (LWR) | $[\psi, \theta]^T$ or $[\psi]^T$ | $\sigma_{\text{MAWS}} \approx 10 - 35\text{ mrad}$; $\sigma_{\text{LWR}} \approx 260 - 785\text{ mrad}$ |
| **Tactical Datalink** (Track) | `DatalinkTrackPacket` (3D Pos/Vel + Cov) | $[\mathbf{p}_{\text{dl}}, \mathbf{v}_{\text{dl}}]^T$ | Quantized + OOSM-propagated $\mathbf{P}_{\text{dl}}$ |

### 1.2 Sequential Joseph-Form EKF/IMM Update for Mixed `MeasurementMask`

Because sensor measurement noise across scalar components ($R, \psi, \theta, \dot{R}$) is uncorrelated ($\mathbf{R} = \text{diag}(\sigma_1^2, \dots, \sigma_m^2)$), Skydwell processes each active bit in `MeasurementMask` as a **sequential scalar update** in `double` precision. This eliminates $m \times m$ matrix inversions entirely (replacing $\mathbf{S}^{-1}$ with a single scalar division $1/S$) and allows bearing-only updates on an **already-promoted `Track3D`** to tighten angular covariance cleanly without corrupting range variance.

> **Track Initiation Boundary (Patch 3.2):** Bearing-only $(\psi, \theta)$ sequential Joseph-form updates in this section apply **strictly** to an already-promoted `Track3D` (for example, an existing radar track coasting through passive IRST updates while `Range` is temporarily masked). Never use a 3D Cartesian IMM update to initiate a 3D track from single-ship bearing-only detections; unpromoted passive detections remain strictly in the isolated 4-state `BearingTrack` (`BearingOnlyTrack`) pool defined in Section 2.1.

Let $\Delta \mathbf{p} = \mathbf{p}_{\text{tgt}} - \mathbf{p}_{\text{own}} = [\Delta x, \Delta y, \Delta z]^T$, horizontal range $\rho = \sqrt{\Delta x^2 + \Delta y^2}$, and slant range $R = \sqrt{\rho^2 + \Delta z^2}$. Azimuth $\psi$ follows Skydwell's live ENU **CCW-from-`+X`** convention (`Math.Atan2(rel.Y, rel.X)` in `SimCore/TrackerAndFusion.cs`), with unit LOS vector `losUnit` $= (\cos\theta\cos\psi,\, \cos\theta\sin\psi,\, \sin\theta)$.

The nonlinear measurement functions $h(\mathbf{x})$ and their $1 \times 9$ Jacobians $\mathbf{H} = \frac{\partial h}{\partial \mathbf{x}}$ (zeros in velocity/acceleration columns except for $\dot{R}$) are:
* **Range:** $h_R(\mathbf{x}) = R$, $\quad \mathbf{H}_R = \begin{bmatrix} \frac{\Delta x}{R} & \frac{\Delta y}{R} & \frac{\Delta z}{R} & \mathbf{0}_{1\times 6} \end{bmatrix}$
* **Azimuth (CCW from `+X`):** $h_\psi(\mathbf{x}) = \text{atan2}(\Delta y, \Delta x)$, $\quad \mathbf{H}_\psi = \begin{bmatrix} -\frac{\Delta y}{\rho^2} & \frac{\Delta x}{\rho^2} & 0 & \mathbf{0}_{1\times 6} \end{bmatrix}$ (equivalently $[-\sin\psi / (R\cos\theta),\, \cos\psi / (R\cos\theta),\, 0,\, \mathbf{0}_{1\times 6}]$)
* **Elevation:** $h_\theta(\mathbf{x}) = \text{atan2}(\Delta z, \rho)$, $\quad \mathbf{H}_\theta = \begin{bmatrix} -\frac{\Delta x \Delta z}{R^2 \rho} & -\frac{\Delta y \Delta z}{R^2 \rho} & \frac{\rho}{R^2} & \mathbf{0}_{1\times 6} \end{bmatrix}$
* **Range-Rate (Doppler):** $h_{\dot{R}}(\mathbf{x}) = \frac{\Delta \mathbf{p} \cdot \Delta \mathbf{v}}{R}$, $\quad \mathbf{H}_{\dot{R}} = \begin{bmatrix} \frac{\Delta \mathbf{v}^T - \dot{R}\hat{\mathbf{u}}^T}{R} & \hat{\mathbf{u}}^T & \mathbf{0}_{1\times 3} \end{bmatrix}$, where $\hat{\mathbf{u}} = \Delta \mathbf{p}/R$ (`losUnit`).

For each active scalar component $k$ with measurement $z_k$ and variance $R_k = \sigma_k^2$:
1. **Innovation (with angle wrapping to $[-\pi, \pi]$ for $\psi, \theta$):**
   $$\nu_k = z_k - h_k(\mathbf{x}), \qquad S_k = \mathbf{H}_k \mathbf{P} \mathbf{H}_k^T + R_k$$
2. **Mahalanobis Gating:** Reject if $d_k^2 = \nu_k^2 / S_k > \gamma_{\text{gate}}$ (e.g., $\gamma_{\text{gate}} = 9.0$ for $3\sigma$ scalar gate, or $\chi^2_{m, 0.99}$ for joint vector gate).
3. **Kalman Gain & State Update:**
   $$\mathbf{K}_k = \frac{1}{S_k} \mathbf{P} \mathbf{H}_k^T, \qquad \mathbf{x}^+ = \mathbf{x} + \mathbf{K}_k \nu_k$$
4. **Joseph-Form Covariance Update (Guaranteed Symmetric Positive-Definite):**
   $$\mathbf{P}^+ = (\mathbf{I} - \mathbf{K}_k \mathbf{H}_k) \mathbf{P} (\mathbf{I} - \mathbf{K}_k \mathbf{H}_k)^T + \mathbf{K}_k R_k \mathbf{K}_k^T$$

*Why Bearing-Only Preserves Range Variance on Promoted Tracks:* Notice that $\mathbf{H}_\psi \cdot \hat{\mathbf{u}} = 0$ and $\mathbf{H}_\theta \cdot \hat{\mathbf{u}} = 0$—the angular Jacobians are strictly orthogonal to the radial LOS vector $\hat{\mathbf{u}}$. Consequently, on an already-promoted `Track3D`, $\mathbf{K}_\psi$ and $\mathbf{K}_\theta$ contract uncertainty exclusively in the cross-range plane while leaving radial range variance $\sigma_R^2 = \hat{\mathbf{u}}^T \mathbf{P} \hat{\mathbf{u}}$ intact.

### 1.3 Track-to-Track Fusion: Scale-Invariant Fast CI, Cholesky Guard & Rumor Prevention

When fusing an ownship track $(\mathbf{x}_1, \mathbf{P}_1)$ with an external datalink track $(\mathbf{x}_2, \mathbf{P}_2)$ (which shares common target process noise $\mathbf{Q}$ and potentially looped-back datalink history), **naive Kalman fusion** ($\mathbf{P}_f^{-1} = \mathbf{P}_1^{-1} + \mathbf{P}_2^{-1}$) assumes zero cross-covariance ($\mathbf{P}_{12} = \mathbf{0}$). Repeated naive fusion at 1–2 Hz double-counts shared information, causing $\mathbf{P}_f$ to collapse toward zero ("overconfident incestuous fusion"), shrinking the Mahalanobis gate until valid measurements are rejected and the track diverges.

**Covariance Intersection (CI)** yields a guaranteed consistent (non-overconfident) fused estimate for *any* unknown cross-covariance $\mathbf{P}_{12}$:

$$\mathbf{P}_f^{-1} = \omega \mathbf{P}_1^{-1} + (1 - \omega) \mathbf{P}_2^{-1}, \qquad \omega \in [0.05, 0.95]$$
$$\mathbf{x}_f = \mathbf{P}_f \left( \omega \mathbf{P}_1^{-1} \mathbf{x}_1 + (1 - \omega) \mathbf{P}_2^{-1} \mathbf{x}_2 \right)$$

**Scale-Invariant Closed-Form $\omega$ Selection (Patch 3.1):**
Using raw unscaled $\operatorname{tr}(\mathbf{P})$ across a 9-state `[pos, vel, acc]` IMM covariance is unit-dependent: position variances ($\sim 10^4\text{ m}^2$) swamp velocity ($\sim 10^2\text{ m}^2/\text{s}^2$) and acceleration ($\sim 10^0\text{ m}^2/\text{s}^4$). Instead, normalize both covariances by a constant diagonal scaling matrix $\mathbf{S} = \operatorname{diag}(100, 100, 100, 20, 20, 20, 5, 5, 5)$ ($L_0 = 100\text{ m}$, $V_0 = 20\text{ m/s}$, $A_0 = 5\text{ m/s}^2$) and clamp $\omega \in [0.05, 0.95]$:

$$\omega = \operatorname{clamp}\!\left(\frac{\operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_2\mathbf{S}^{-1})}{\operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_1\mathbf{S}^{-1}) + \operatorname{tr}(\mathbf{S}^{-1}\mathbf{P}_2\mathbf{S}^{-1})},\; 0.05,\; 0.95\right)$$

**Symmetry & Cholesky Regularization Guard:** Before inverting $\mathbf{P}_1$, $\mathbf{P}_2$, and $\mathbf{Y}_f = \omega \mathbf{P}_1^{-1} + (1 - \omega)\mathbf{P}_2^{-1}$, enforce symmetry and minimum diagonal jitter $\mathbf{P} \leftarrow \frac{1}{2}(\mathbf{P} + \mathbf{P}^T) + \epsilon \mathbf{I}$ ($\epsilon = 10^{-6}$ scaled by $\mathbf{S}^2$), then invert using deterministic lower-triangular Cholesky (`LL^T`) in `double` precision (`CovMatrix9`, `stackalloc double[81]`).

**Cyclic Rumor-Loop Prevention:** Attach a 64-bit `ulong ContributorMask` (one bit per network participant) and `uint LastFusedTick` to every track. Skip fusion whenever an incoming datalink track contributes no new network participants from the same or older source tick:

```csharp
if ((incoming.ContributorMask & ~local.ContributorMask) == 0 &&
    incoming.TimestampTick <= local.LastFusedTick)
    return; // Prevent cyclic echo / rumor-loop double-counting
```

> **Skydwell CPU / Determinism Note:** Execute Fast CI on the $6 \times 6$ position-velocity subblock $(\mathbf{p}, \mathbf{v})$ (or $3 \times 3$ position block for surveillance-only links) when acceleration is unmeasured by the datalink, or the full $9 \times 9$ `CovMatrix9` when full IMM covariance is transmitted, strictly in `double` precision with `stackalloc double[81]` (zero heap allocations).

---

## 2. Bearing-Only Tracking, Passive Ranging & Multi-Ship Triangulation

### 2.1 Isolated `BearingTrack` Pool & Promotion Gates (Patch 3.2)

For a single sensor observing only $(\psi, \theta)$ of a constant-velocity target, the relative trajectory $\Delta \mathbf{p}(t) = \Delta \mathbf{p}_0 + \Delta \mathbf{v} t$ scaled by any constant $\alpha > 0$ produces the **exact same sequence of bearing angles** $(\psi(t), \theta(t))$. Thus, **range $R$ is mathematically unobservable** unless the ownship executes a cross-range acceleration maneuver ($\mathbf{a}_{\text{own}} \times \hat{\mathbf{u}} \neq \mathbf{0}$) that breaks the scaling symmetry.

**Range Collapse Failure Mode:** If a 3D Cartesian EKF is initialized with a bearing-only measurement and an arbitrary nominal range $R_0$ with huge $\sigma_{R_0}$, nonlinear linearization errors in $\mathbf{H}_\psi, \mathbf{H}_\theta$ create spurious range-bearing cross-covariances that cause the estimated range to prematurely collapse toward $R \to 0$ ("premature covariance collapse").

**Deterministic Skydwell Architecture (Two-Pool Separation):**
* **Isolated 4-State `BearingTrack` (`BearingOnlyTrack`) Pool (`HasValidRange == false`):** `TrackerAndFusion` maintains two separate fixed-slot pools: `Track3D[MaxTracks]` (9-state CV/CA IMM using `CovMatrix9` in `double`) and `BearingTrack[MaxBearingTracks]`. Single-ship bearing-only detections stay strictly in `BearingTrack` using a 4-state angular filter $\mathbf{x}_{\text{bo}} = [\psi, \theta, \dot{\psi}, \dot{\theta}]^T$ in the world-ENU tangent frame (decoupled from own-ship body roll/pitch, with `HasValidRange == false`, `MeasurementMask` excluding `Range`, and finite-only `0.0` stored in masked range/variance fields—never `NaN` or `Infinity`). Bearing-only detections **never** enter `Track3D` directly.
* **Mandatory Promotion Gates (at least one required to spawn/promote into `Track3D`):**
  1. **Active Radar `Range`:** Own-ship active radar return where `MeasurementMask` includes `Range`.
  2. **Active LRF `Range`:** Own-ship Laser Rangefinder return where `MeasurementMask` includes `Range`.
  3. **Validated Multi-Ship Triangulation:** Two-or-more-ship passive triangulation passing **all three** guards:
     * Crossing angle $5^\circ \le \psi_{\text{cross}} \le 175^\circ$,
     * Position GDOP $\sigma_{\text{pos}} \le 0.25 \cdot \min(R_A, R_B)$,
     * Normalized skew-line miss distance $\chi^2_\perp = d_\perp^2 / \sigma_\perp^2 \le 6.63$ ($\chi^2_{1, 0.99}$).
  4. **Angularly Gated 3D Datalink Track:** Received 3D datalink track matching the bearing track within angular Mahalanobis distance $d_{\text{ang}}^2 \le \chi^2_{2, 0.99} = 9.21$.
* **Own-Ship Passive Ranging Restriction (Modern Gen 4 IRST/ESM Only):** Single-ship passive ranging promotion is permitted **only** when `SensorProfile.SupportsOwnShipPassiveRanging == true` AND integrated own-ship cross-range displacement perpendicular to LOS satisfies $\Delta s_\perp \ge 1500\text{ m}$ over a coherent window with monotonic bearing curvature. It is explicitly disabled for Cold War IRSTs and RWRs.

### 2.2 Multi-Ship Passive Triangulation & GDOP

When two platforms at positions $\mathbf{p}_A, \mathbf{p}_B$ (baseline $B = \|\mathbf{p}_B - \mathbf{p}_A\|$) share unit LOS vectors $\hat{\mathbf{u}}_A, \hat{\mathbf{u}}_B$ over datalink, the closest-point-of-approach (CPA) intersection solves:

$$\begin{bmatrix} 1 & -\hat{\mathbf{u}}_A \cdot \hat{\mathbf{u}}_B \\ \hat{\mathbf{u}}_A \cdot \hat{\mathbf{u}}_B & -1 \end{bmatrix} \begin{bmatrix} R_A \\ R_B \end{bmatrix} = \begin{bmatrix} (\mathbf{p}_B - \mathbf{p}_A) \cdot \hat{\mathbf{u}}_A \\ (\mathbf{p}_B - \mathbf{p}_A) \cdot \hat{\mathbf{u}}_B \end{bmatrix}$$

Let $\sin\psi_{\text{cross}} = \|\hat{\mathbf{u}}_A \times \hat{\mathbf{u}}_B\|$ be the sine of the crossing angle $\psi_{\text{cross}}$ between the two LOS rays, and $d_\perp = \frac{|(\mathbf{p}_B - \mathbf{p}_A) \cdot (\hat{\mathbf{u}}_A \times \hat{\mathbf{u}}_B)|}{\sin\psi_{\text{cross}}}$ be the 3D ray-skew miss distance.

* **Triangulated Position:** $\mathbf{p}_{\text{est}} = \frac{1}{2}\left( (\mathbf{p}_A + R_A \hat{\mathbf{u}}_A) + (\mathbf{p}_B + R_B \hat{\mathbf{u}}_B) \right)$ (valid only if $R_A > 0$, $R_B > 0$, $5^\circ \le \psi_{\text{cross}} \le 175^\circ$, $\chi^2_\perp = d_\perp^2 / \sigma_\perp^2 \le 6.63$, and $\sigma_{\text{pos}} \le 0.25 \cdot \min(R_A, R_B)$).
* **Geometric Dilution of Precision (GDOP) & Position Error:**
  $$\sigma_{\text{pos}} = \frac{\sqrt{(R_A \sigma_{\theta,A})^2 + (R_B \sigma_{\theta,B})^2}}{\sin\psi_{\text{cross}}}$$
  For equal sensor angular error $\sigma_\theta$ (rad) and symmetric range $R \approx R_A \approx R_B$, $\sigma_{\text{pos}} \approx \frac{\sqrt{2} R \sigma_\theta}{\sin\psi_{\text{cross}}} \approx \frac{\sqrt{2} R^2 \sigma_\theta}{B}$.
  *Example:* Two fighters with IRST ($\sigma_\theta = 0.5\text{ mrad}$) separated by $B = 20\text{ km}$ tracking a target at $R = 60\text{ km}$ ($\psi_{\text{cross}} \approx 19^\circ$, $\sin\psi_{\text{cross}} \approx 0.33$): $\sigma_{\text{pos}} \approx 128\text{ m}$ ($\le 0.25 \cdot 60\text{ km}$, weapons-grade passive track). With RWR ($\sigma_\theta = 35\text{ mrad}$): $\sigma_{\text{pos}} \approx 9.0\text{ km}$ (coarse cueing only if within $0.25\min(R_A, R_B)$).

### 2.3 Blind 3-Pass Triangulation & Ghost Ambiguity Preservation (Patch 3.3)

When two sensors observe $N$ targets in the same plane, their $N$ rays per sensor create $N^2$ intersections: $N$ true targets and $N(N-1)$ **ghosts**. Skydwell matches strobes **blindly** (zero ground-truth `EntityHandle` matching) using a deterministic, zero-allocation 3-pass solver:

1. **Pass 1 — Pairwise Candidate Generation:** For all strobe pairs $(i \in \text{Ship } A,\; j \in \text{Ship } B)$ with compatible domain/signature (RWR: $|f_i - f_j| \le 3\sigma_f$ and PRI match; IRST: same band class), compute skew-line closest point $\mathbf{p}_{ij}$, ranges $(R_A, R_B)$, crossing angle $\psi_{ij}$, GDOP $\sigma_{\text{pos},ij}$, and epipolar skew statistic $\chi^2_{\perp,ij} = d_{\perp,ij}^2 / \sigma_{\perp,ij}^2$. Discard if $R_A \le 0$, $R_B \le 0$, $\psi_{ij} \notin [5^\circ, 175^\circ]$, $\sigma_{\text{pos},ij} > 0.25 \cdot \min(R_A, R_B)$, or $\chi^2_{\perp,ij} > 6.63$.
2. **Pass 2 — Multi-Sensor Consensus Scoring:** For each surviving candidate $\mathbf{p}_{ij}$, check whether a 3rd ship $C$ has a strobe passing within the angular Mahalanobis gate $\chi^2_2 \le 9.21$ ($\chi^2_{2, 0.99}$) of $\mathbf{p}_{ij}$. Triple-ray consensus cuts ghost probability to near zero.
3. **Pass 3 — 2-Ship Ambiguity Preservation (Anti-Cheat Rule):** If only 2 ships participate and any strobe $i$ participates in $\ge 2$ valid candidates with $\chi^2_\perp \le 6.63$ (classic coplanar $N \times N$ ghost grid):
   * Resolve 1-to-1 assignment **only** if observable angular-rate consistency ($\dot{\mathbf{u}}_A, \dot{\mathbf{u}}_B$ consistent with a physical target velocity $|\mathbf{v}| \le 1200\text{ m/s}$) uniquely eliminates ghosts.
   * Otherwise, **preserve the ambiguity**: emit all geometrically valid candidates with `TrackConfidence = TentativeGhostAmbiguous` (**prohibited from weapons launch; eligible only for active radar verification cueing**). Reject any candidate yielding $|\mathbf{v}| > 1200\text{ m/s}$.

---

## 3. Cross-Domain Sensor Cueing (Zero Spooky Action)

In Skydwell, an active radar (`ApertureScheduler`) **never** queries ground-truth entity positions when cued by a passive sensor (`IRST`, `RWR`) or datalink track. It consumes strictly the fused `Track3D` state $(\mathbf{x}, \mathbf{P})$ or `BearingTrack` state $(\psi, \theta, \dot{\psi}, \dot{\theta})$ and its `HasValidRange` flag:

1. **Compute Angular Uncertainty Cone:** Project the $3 \times 3$ position covariance $\mathbf{P}_{pp}$ (or `BearingTrack` angular covariance) onto the radar's local azimuth/elevation tangent plane:
   $$\sigma_\psi = \sqrt{\mathbf{H}_\psi \mathbf{P} \mathbf{H}_\psi^T}, \qquad \sigma_\theta = \sqrt{\mathbf{H}_\theta \mathbf{P} \mathbf{H}_\theta^T}$$
2. **Define Acquisition Basket (`Stt` / `Ram` / `Acm`):**
   * **Angular Search Sector:** $\Delta\psi_{\text{cue}} = \max(\theta_{\text{3dB}},\ 6\sigma_\psi)$, $\Delta\theta_{\text{cue}} = \max(\theta_{\text{3dB}},\ 6\sigma_\theta)$ (covering $\pm 3\sigma$ around the cued LOS).
   * **Range Gate:**
     * If `HasValidRange == true` (datalink or validated triangulated `Track3D` without `TentativeGhostAmbiguous` ambiguity): Set narrow range gate $R_{\text{gate}} = \hat{R} \pm 3\sqrt{\mathbf{H}_R \mathbf{P} \mathbf{H}_R^T}$ (minimizes dwell time and LPI RF exposure).
     * If `HasValidRange == false` (single-ship `BearingTrack` from IRST or RWR strobe): Command a **full-range-unambiguous search** ($R \in [R_{\min}, R_{\max}]$) inside the narrow angular basket $\Delta\psi_{\text{cue}} \times \Delta\theta_{\text{cue}}$.
3. **Tactical Consequence:** An IRST cue ($\sigma_\theta \approx 0.5\text{ mrad}$) lets an AESA radar snap a single pencil beam directly onto a stealth target for $< 50\text{ ms}$ (minimal RWR warning), whereas an RWR strobe cue ($\sigma_\psi \approx 5^\circ$, no elevation) forces a wide $30^\circ$ elevation-bar scan.

---

## 4. Latency-Modeled Tactical Datalinks (By Era)

### 4.1 Physical Link Constraints

Every datalink transmission between sender $A$ and receiver $B$ is gated by physical RF propagation:
* **Horizon & Terrain LOS:** Standard $4/3$-Earth RF horizon ($R_{\max,\text{RF}} \approx 4.124(\sqrt{h_A} + \sqrt{h_B})\text{ km}$) + terrain heightfield LOS check. Satellite/relayed links bypass horizon only if a relay node (e.g., AWACS) has simultaneous LOS to both $A$ and $B$.
* **Antenna Pattern, FOR & LPI / RWR Detectability:**
  * *Omni Broadcast (Voice GCI, Link-4A, Link-16):* Radiates $360^\circ$; detectable by enemy ESM/ELINT receivers within RF horizon (though Link-16 frequency-hopping spread spectrum resists narrowband jamming).
  * *Directional Narrow-Beam LPI (MADL, IFDL):* Ku/X-band phased array ($\theta_{\text{beam}} \approx 2^\circ - 5^\circ$); enforces **strict antenna field-of-regard (FOR) checks** in addition to $4/3$-Earth RF + terrain LOS, immune to side-lobe jamming and virtually undetectable by enemy RWR outside the narrow inter-aircraft corridor.
* **Quantization & Cadence:** Positions are quantized to era-specific grid resolutions (e.g., Link-16 J3.2 air track $\approx 15 - 50\text{ m}$); TDMA slots impose deterministic update intervals ($T_{\text{slot}} \approx 0.5 - 12\text{ s}$ for Link-16, $0.1 - 0.5\text{ s}$ for MADL/IFDL).

### 4.2 Zero-Rewind Out-of-Sequence Measurements (OOSM) & Maneuver Inflation (Patch 3.4)

A datalink packet timestamped at $t_m$ arrives at ownship at current simulation time $t_k = t_m + \Delta t$ with latency $\Delta t = t_k - t_m > 0$. Rewinding the simulation or storing deep covariance histories is prohibited. Skydwell uses **Zero-Rewind Forward Propagation with Maneuver Covariance Inflation**:

1. **Stale Discard Cutoff:** Discard incoming packets immediately if $\Delta t > \Delta t_{\max}$ (`6.0 s` for fighter tactical links; `15.0 s` for AWACS surveillance links). Note that WWII Voice GCI never enters 3D IMM or automated OOSM fusion (see Section 4.3).
2. **Deterministic Forward Propagation (with Exponential Acceleration Damping):**
   Using $\mathbf{F}_{\text{CV}}(\Delta t)$ with exponential damping on stale acceleration ($\mathbf{a}_{\text{dl}} \cdot e^{-\Delta t / \tau_a}$, $\tau_a = 2.0\text{ s}$, so a multi-second-old $7\text{ G}$ pull does not extrapolate wildly into space) and maneuver process noise $\mathbf{Q}_{\text{man}}(\Delta t;\, q_{\text{man}})$ applied per ENU axis with $q_{\text{man}} = 625\text{ m}^2/\text{s}^5$ $\bigl((25\text{ m/s}^2)^2 / \text{s}\bigr)$:
   $$\hat{\mathbf{x}}_{\text{dl}}(t_k \mid t_m) = \mathbf{F}_{\text{CV}}(\Delta t)\,\mathbf{x}_{\text{dl}}(t_m)$$
   $$\mathbf{P}_{\text{dl}}(t_k \mid t_m) = \mathbf{F}_{\text{CV}}(\Delta t)\,\mathbf{P}_{\text{dl}}(t_m)\,\mathbf{F}_{\text{CV}}(\Delta t)^T + \mathbf{Q}_{\text{man}}(\Delta t;\, q_{\text{man}})$$
   where the 1D `[pos, vel, acc]` block $\mathbf{Q}_{\text{1D}}(\Delta t)$ is:
   $$\mathbf{Q}_{\text{1D}}(\Delta t) = q_{\text{man}} \begin{bmatrix} \frac{\Delta t^4}{4} & \frac{\Delta t^3}{2} & \frac{\Delta t^2}{2} \\ \frac{\Delta t^3}{2} & \Delta t^2 & \Delta t \\ \frac{\Delta t^2}{2} & \Delta t & 1 \end{bmatrix}$$
3. **Fuse via Scale-Invariant Fast CI (Section 1.3):**
   Fuse $(\hat{\mathbf{x}}_{\text{dl}}(t_k \mid t_m), \mathbf{P}_{\text{dl}}(t_k \mid t_m))$ with ownship's current track $(\mathbf{x}_{\text{own}}(t_k), \mathbf{P}_{\text{own}}(t_k))$ after passing the `ContributorMask` rumor-loop gate. Because $\mathbf{Q}_{\text{man}}$ grows as $\Delta t^4$ in position, a $2.5\text{ s}$ delayed Link-16 track or $10\text{ s}$ AWACS track inflates $\mathbf{P}_{\text{dl}}(t_k \mid t_m)$ naturally, yielding $\omega \to 0.95$ so stale offboard data never drags a fresh onboard radar/IRST track off-target while still seamlessly filling blind-spot dropouts when own-ship holds no local track.

### 4.3 Historical Era Datalink Capability Matrix (Patch 3.5)

| Era / Link | Network Topology & RF Band | Cadence & Latency $\Delta t$ | Fire-Control Fusion Allowed? | Horizon, LOS & Antenna Gate | RWR / ESM Detectability & Jamming Vulnerability |
| :--- | :--- | :---: | :--- | :--- | :--- |
| **WWII Voice GCI** (Dowding / Freya-Würzburg) | Ground/Ship $\to$ Fighter HF/VHF Omni Voice | $15 - 30\text{ s}$ cadence; $10 - 25\text{ s}$ delay | **NO** (quantized SA plot & manual cue only; never enters 3D IMM) | VHF/HF; terrain-masked for VHF | High ESM detectability (unencrypted omni voice); High jamming vulnerability (narrowband voice barrage). |
| **Cold War Lazur-M / Link-4A** (1960s–70s) | Hub-and-spoke GCI/CIC $\to$ Fighter UHF/VHF Omni | $1 - 4\text{ s}$ cadence; $0.5 - 1.5\text{ s}$ delay | **Steering / cueing vector only** (no peer-to-peer fighter mesh) | $4/3$-Earth RF + terrain LOS to GCI/CIC | High ESM detectability (omni UHF/VHF telemetry); Medium–High jamming vulnerability (fixed/limited-channel). |
| **Link-16 (JTIDS / MIDS)** (1990s–Present) | Omni UHF TDMA mesh (`960–1215 MHz`, FHSS) | $0.5 - 12\text{ s}$ slot cadence; $0.2 - 2.0\text{ s}$ delay | **YES** (via OOSM + Fast CI; LOAL midcourse cueing) | $4/3$-Earth RF + terrain LOS (relay requires live relay node) | Moderate ESM detectability (wideband ELINT); Low–Moderate jamming vulnerability (FHSS/DSSS processing gain; degradable by high-ERP wideband barrage). |
| **MADL / IFDL (5th Gen)** (2005–Present) | Directional phased-array Ku/X-band mesh | $0.1 - 0.5\text{ s}$ cadence; $0.05 - 0.2\text{ s}$ delay | **YES** (high-rate OOSM + Fast CI + cooperative passive triangulation) | $4/3$-Earth RF + terrain LOS + **strict antenna FOR check** | Very Low / LPI (undetectable off-axis; interceptable only inside narrow mainlobe); Very Low jamming vulnerability (narrow beam spatial rejection + waveform spread). |

> **Skydwell CPU / Determinism Note:** Implement datalink packets in a fixed-size ring buffer (`DatalinkPacketRing` over `Span<DatalinkPacket>`, sorted by `DeliveryTick`). At each fixed-step tick, pop packets where `DeliveryTick <= CurrentTick` in deterministic `SenderId` order, apply the $\Delta t > \Delta t_{\max}$ cutoff and `ContributorMask` check, run forward propagation $\mathbf{F}_{\text{CV}}(\Delta t)$ with exponential acceleration damping and $\mathbf{Q}_{\text{man}}(\Delta t)$, and execute `double`-precision Fast CI—guaranteeing bit-identical replays with zero heap allocations.
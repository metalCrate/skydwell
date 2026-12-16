# Automated review

Commit: cae254cda597f2bc07eeb0e12eefd3164b1a4b37

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Adversarial review handoff — Phase 3D TrackerAndFusion recheck

## Scope
Reviewed commit `cae254cda597f2bc07eeb0e12eefd3164b1a4b37` against base `31e8fc65fa8de3ace6b6999c8c96b7fd7bc266cc` using the supplied diff and worktree files:
- `SimCore/TrackerAndFusion.cs`
- `SimCore/RfContracts.cs`
- `SimCore/WaveformEmitter.cs`, `SimCore/FrontEndReceiver.cs`, `SimCore/ApertureScheduler.cs`
- `SimTests/TrackerFusionTests.cs`, `SimTests/FrontEndEccmTests.cs`, `SimTests/ApertureWaveformTests.cs`
- `Docs/CONTRACTS.md`

The export has no `.git` directory (`ls -a` shows no `.git`; `git log`/`git status` produced no output), so commit/base ancestry and an isolated F1–F10 delta could not be independently reconstructed from Git. I reviewed the supplied base-to-head diff against the current worktree.

## Recheck of prior findings F1–F10
- **F1 fixed:** `PredictCv` now uses `q*dt^3/3`, `q*dt^2/2`, `q*dt` (`SimCore/TrackerAndFusion.cs:522-524`), matching `CvProcessNoiseM2ps3`.
- **F2 partially fixed — see finding 1.** Angle-only gating now includes track covariance, but the azimuth projection is wrong at non-zero elevation.
- **F3 fixed:** `ValidateStepInputs` checks active-track timestamp finiteness and ordering before mutation (`SimCore/TrackerAndFusion.cs:1120-1134`); the partial-mutation and NaN-timestamp probes are now rejected.
- **F4 partially fixed — see finding 3.** Timestamp ordering and drop-threshold staleness are checked in `QueryOrdnanceTrackEstimate` (`SimCore/TrackerAndFusion.cs:234-248`), but non-finite state still returns `Valid=true` with NaN.
- **F5 fixed:** `trk = default` occurs before `LastRangeRateMps` is populated (`SimCore/TrackerAndFusion.cs:288-294`).
- **F6 fixed:** `UpdateTrackWithDetection` returns immediately when `AdvanceInitiationWindow` drops the tentative track (`SimCore/TrackerAndFusion.cs:338-343`).
- **F7 mostly fixed, with residual contract gap — see finding 2.** Fake zero-angle application is prevented, but detections with valid masked axes without both angles are silently discarded.
- **F8 fixed:** `nextTrackId == 0` is rejected before mutation (`SimCore/TrackerAndFusion.cs:1098`).
- **F9 partially addressed — see finding 4.** The new test verifies exponential acceleration decay, but the old vacuous `IsAngleOnly` assertion remains.
- **F10 fixed:** `Docs/CONTRACTS.md:307` now matches bounded exponential acceleration decay.

## Findings

### 1. Medium — Angle-only Mahalanobis azimuth variance is still wrong off the horizontal plane
`SimCore/TrackerAndFusion.cs:832-870` projects position covariance onto `eAz`/`eEl` unit vectors and divides both by `rangeSq = r²`. The spherical Jacobian used elsewhere (`BuildSphericalCovariance`, `SimCore/TrackerAndFusion.cs:930-970`) uses `r*cos(el)` for azimuth: `∂p/∂az = r*cos(el)*eAz`. Therefore the angular azimuth variance is `eAzᵀ P eAz / (r*cos el)²`, not `/ r²`. Dividing by `r²` underestimates the azimuth variance by `cos²(el)`, making gating too strict at high elevation. The projection also ignores az/el cross-covariance and between-mode spread (the range branch includes mode spread, the angle branch does not).

Evidence: A probe (temporary `net8.0` console project referencing `SimCore/bin/Release/net8.0/SimCore.dll`) initialized an angle-only track at `az=0, el=1.2, sigma=0.01`, then stepped at `t=0.1` with `az=0.06` at the same elevation. Observed output:
```
el=0.00 dAz=0.06 -> state0=Firm state1=Dropped
el=1.20 dAz=0.06 -> state0=Tentative state1=Tentative
```
At `el=1.2`, the probe measured `P_az=2979.3`, `r=15000`, `cosEl=0.3624`, giving `sAzImpl=1.132E-004`, `d2Impl=31.8 > 25` under the implementation, while the correct azimuth variance `P_az/(r²cos²el)+sigma²=2.008E-004` gives `d2Correct=17.9 < 25`, so it should associate. The new F2 test only runs at `el=0` (`SimTests/TrackerFusionTests.cs:248-258`), so it does not catch this.

### 2. Low — `Step` silently discards detections whose mask omits either angle bit, contradicting the `MeasurementMask` contract
`Docs/CONTRACTS.md:260` states: “Each set bit in `MeasurementMask` includes its value and variance in the innovation. Omit unset axes from H and R and store finite zero in their slots.” However:
- `ComputeMahalanobisDistanceSq` returns `+Infinity` whenever either `Azimuth` or `Elevation` is unset (`SimCore/TrackerAndFusion.cs:769-772`), so a detection carrying only `Range` or only `Doppler` can never associate with an existing track.
- Initiation skips such detections (`SimCore/TrackerAndFusion.cs:180-183`).
- `UpdateTrackWithDetection` has a Doppler branch that does not require angles (`SimCore/TrackerAndFusion.cs:392-405`), but it is unreachable from `Step` for angle-less masks because gating always returns `+Infinity`.
- Both `Step` validation and `UpdateTrackWithDetection` accept these masks without rejecting them, so the detection is silently consumed/ignored.

Evidence: A probe stepped a Firm Full3D track at `t=0` and then fed a detection with `Mask=Range` at `t=0.1` at the same position. Observed output:
```
rangeOnly: state=Firm xChanged=0 lastUpdate=0.1 lastDet=0 newTrack1=Dropped
```
The range observation neither updated the track nor seeded a new track.

### 3. Low — `QueryOrdnanceTrackEstimate` and `Step` do not validate non-finite track state/covariance
`QueryOrdnanceTrackEstimate` validates only timestamps/order (`SimCore/TrackerAndFusion.cs:234-238`) and `Step` validates timestamps, mode probabilities, and outcomes (`SimCore/TrackerAndFusion.cs:1128-1150`), but neither checks finiteness of `CvState.X/P` or `CaState.X/P`. A malformed Firm track therefore passes validation and returns `Valid=true` with NaN kinematics. Probe output:
```
nanStateQuery: Valid=True PosX=NaN
```
This is a residual input-validation gap from the F3/F4 malformed-track class.

### 4. Low — Prior F9 vacuous assertion remains in the velocity-angle-only test
`SimTests/TrackerFusionTests.cs:225` still asserts `Assert.False(tracks[1].IsAngleOnly)` after `tracks[1]` was initiated from a Full3D range detection, so `IsAngleOnly` was already false before the `VelocityAngleOnly` update. The assertion cannot detect a broken angle-only update path. The new range-drift check (`SimTests/TrackerFusionTests.cs:227-228`) adds some coverage, and the new exponential-decay test at `SimTests/TrackerFusionTests.cs:299-316` is meaningful, but the old vacuous assertion remains and there is still no test of an angle-only (non-Doppler) update preserving 3D range.

## Evidence and commands run
Environment prefix for all dotnet commands:
`env PROGRAMDATA='C:\ProgramData' ALLUSERSPROFILE='C:\ProgramData' ProgramFiles='C:\Program Files' 'ProgramFiles(x86)=C:\Program Files (x86)' NUGET_COMMON_APPLICATION_DATA='C:\ProgramData' DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER=1`

- `dotnet build -c Release -m:1 -nodeReuse:false --disable-build-servers -v:m`
  - Exit `0`; `Build succeeded. 0 Warning(s), 0 Error(s)`.
- `dotnet test -c Release --no-build --disable-build-servers --filter "FullyQualifiedName~TrackerFusionTests"`
  - Exit `0`; `Passed! - Failed: 0, Passed: 6, Skipped: 0, Total: 6`.
- `dotnet test -c Release --no-build --disable-build-servers`
  - Exit `0`; `Passed! - Failed: 0, Passed: 346, Skipped: 4, Total: 350`.
- `dotnet test -c Release -p:SimInvariants=true -m:1 -nodeReuse:false --disable-build-servers`
  - Exit `0`; `Passed! - Failed: 0, Passed: 348, Skipped: 4, Total: 352`.
- `dotnet format --verify-no-changes --no-restore`
  - Exit `0`; only `Warnings were encountered while loading the workspace...` (no formatting diffs reported).
- Temporary out-of-repo probes created with `mktemp -d`, referencing `SimCore/bin/Release/net8.0/SimCore.dll`, run with `dotnet run -c Release --disable-build-servers`:
  - Angle-only elevation probe output as quoted in findings 1.
  - Range-only masked detection probe output as quoted in finding 2.
  - NaN-state query probe output as quoted in finding 3.

## Verification limits
- Local Windows x64, .NET SDK `9.0.302`, targeting `net8.0`; no CI or alternate OS run.
- No `.git` metadata in the export, so commit/base identity and the exact subset of changes attributable to the recheck commit were not independently verified.
- Probes were run from temporary directories outside the repository and are not committed tests.

```findings
[
  {
    "severity": "medium",
    "title": "Angle-only Mahalanobis azimuth variance divides by r^2 instead of (r*cos(el))^2, rejecting valid high-elevation angle-only measurements",
    "location": "SimCore/TrackerAndFusion.cs:869"
  },
  {
    "severity": "low",
    "title": "Step silently discards detections missing Azimuth/Elevation mask bits even when valid Range or Doppler bits are set, contradicting MeasurementMask contract",
    "location": "SimCore/TrackerAndFusion.cs:769"
  },
  {
    "severity": "low",
    "title": "QueryOrdnanceTrackEstimate and Step validate timestamps/mode probabilities but not finite track state/covariance, returning Valid=true with NaN kinematics",
    "location": "SimCore/TrackerAndFusion.cs:234"
  },
  {
    "severity": "low",
    "title": "VelocityAngleOnly test still asserts IsAngleOnly on a track that was already 3D, so the assertion is vacuous",
    "location": "SimTests/TrackerFusionTests.cs:225"
  }
]
```

# Phase 4A follow-up — curved-Earth background ray termination

Status: implemented and independently reviewed

## Defect

`OpticalPathIntegrator.TryTerrainBackgroundHit` extended the target-plane background ray with flat-projected endpoints (`toM + u * t`) and handed them to `PlanarTerrainService.RaycastLos(..., HorizonModel.OpticalGeometric)`. `PlanarTerrainService` interprets endpoint `.Z` values as altitudes above the curved optical datum and subtracts chord sag `d^2/(2R) * s(1-s)`. Flat-projected endpoints omit the rise of a straight ray above the curved datum, `+(h*t)^2/(2R)`, so the chord sag was applied twice. Consequently:

- a horizontal ray at 1,000 m over large flat terrain reached the 300 km probe limit with `endPos.Z = 1,000 m`, giving a false midpoint clearance of `1000 - 300000^2/(8*6371000) = -765.8 m` and returning `Terrain`/`Water` instead of `Sky`;
- a limb-clearing look-down ray from 12 km through 10 km at 45 km range reached `endPos.Z = -3,320 m` at the 300 km probe limit and falsely returned `Terrain` instead of `Sky`.

## Fix (`SimCore/OpticalPathIntegrator.cs`, `TryTerrainBackgroundHit`)

For a unit background direction `u`, horizontal speed `h = sqrt(u.X^2 + u.Y^2)`, and path distance `t` from `to`, the straight ray's altitude above the curved optical datum (`R = OpticalMath.OpticalEarthRadiusM = 6,371,000 m`) is

`z_ray(t) = to.Z + u.Z*t + (h*t)^2/(2R)`.

For `PlanarTerrainService`, terrain rays are clipped to `Bounds` in `t` as before, then the clearance `z_ray(t) - Height(x(t), y(t))` is solved directly as a quadratic `a*t^2 + b*t + c` over `[max(0,tEnter), min(maxDistanceM,tExit)]`:

- `Height` along the ray is sampled at the clipped endpoints and interpolated linearly (exact for the planar service);
- `a = h^2/(2R)`, `b = u.Z - heightSlope`, `c = to.Z - hStart + heightSlope*tStart`;
- for `a > 0` the stable quadratic roots give the interval `[rootLow, rootHigh]` on which clearance `<= 0`; the first intersection is `max(tStart, rootLow)` when the interval overlaps `[tStart, tEnd]`;
- the degenerate `h = 0` vertical ray reduces to the linear clearance root;
- the hit position is `(to.X + u.X*tHit, to.Y + u.Y*tHit, Height(xHit,yHit))`, with the planar surface normal/material, and `BackgroundRangeM = tHit` (exact straight-ray path distance, not a chord length).

Generic `ITerrainService` probes keep the same curved ray: the far endpoint is raised to `z_ray(BackgroundMaxRangeM)` before `RaycastLos(..., OpticalGeometric)` so the service's chord sag cancels. Because the elevated chord is slightly longer than the straight-ray path parameter, the hit distance is recovered from the hit's horizontal motion along `u` (falling back to the service's `HitDistanceM` only for a vertical probe).

The computation is in-place and allocation-free; no public signatures changed.

## Regression tests (`SimTests/EoIrEnvironmentTests.cs`)

- `HorizontalRayAtClutterHeightOverFlatTerrainTerminatesInSkyNotGround` — `From=(0,0,1000)`, `To=(5000,0,1000)` over a flat ±220 nm `PlanarTerrainService`; asserts unobstructed target LOS and `BackgroundKind.Sky`.
- `LookDownLimbClearingRayOverFlatTerrainTerminatesInSkyNotGround` — `From=(0,0,12000)`, `To=(45000,0,10000)` over the same terrain; asserts `BackgroundKind.Sky`.
- `SteepLookDownRayHitsFlatTerrainAtTheCurvedEarthIntersectionDistance` — `From=(0,0,5000)`, `To=(10000,0,4000)`; asserts `BackgroundKind.Terrain` and `BackgroundRangeM` equals the analytic positive root of `z_ray(t)=0` to six decimal places (~41,547.508 m, 0.015 m inside the exact spherical Earth intersection).
- `GenericTerrainProbeAppliesCurvedEarthElevationAndRecoversRange` — the same horizontal-sky and steep-terrain-hit cases through an `ITerrainService` forwarder that does not expose the concrete planar type; asserts `Sky`, `Terrain`, and the analytic range.

`Docs/CONTRACTS.md` optical-path "Two-layer path and background" bullet and the `EoIrEnvironmentTests` fact count (19) were updated in the same change.

## Verification

| Gate | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | exit 0 |
| `dotnet build -c Release -m:1 -nodeReuse:false` | 0 warnings, 0 errors |
| Standard runner | 850 discovered, **846 passed**, 0 failed, 4 skipped (pre-existing CSV-reference tests) |
| `-p:SimInvariants=true` build + runner | 0 warnings, 0 errors; 856 discovered, **852 passed**, 0 failed, 4 skipped |
| `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | `atmospheres=1 terrains=1 config-set-hash=0x0e611e8b752f5590 airframes=3` |
| Focused `EoIrEnvironmentTests` | 19/19 passed |

## Independent review

Independent Pi run `f9dc514f3da24258b18ca5df8d9d63dd` (request `1181`, thinking high) reviewed fix commit `85830d4240bb9b7b2042fa32a87c0782f3efca0d` and returned **`APPROVED`** with outcome `1182` and no findings. Its report is preserved at [review-1181-f9dc514f3da24258b18ca5df8d9d63dd.md](review-1181-f9dc514f3da24258b18ca5df8d9d63dd.md).

The reviewer confirmed the quadratic clearance matches the documented curved datum, the stable roots select the earliest non-positive clearance interval, hit position/normal/material/range come from the straight-ray parameter, generic probe elevation and range recovery are consistent, the tests exercise the real behaviors, and docs align with no public API or allocation change. The review was static (reviewer executed no commands), so the gate table above is lead-run evidence. The reviewer also noted that the new Moldarium objective `phase-4a-background-ray-fix` (event `1180`) is proposed rather than user-approved in Moldarium; this approval covers the code and documentation only and is not by itself authorization for Slice 4B.

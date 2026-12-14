# Phase 1C asset baker handoff

The authoring directory contains one YAML document per `.yaml` or `.yml` file. The examples below are exercised by the checked-in synthetic configs. Asset configs are startup inputs. They contain no runtime references to other assets in these two schemas. Airframe role 3 remains reserved until its feature ticket defines a payload.

## YAML schema 1

Use exact snake-case keys. Alternate units spell the same field with a different suffix and are mutually exclusive. Lengths accept `_m` or `_nm`; times accept `_s` or `_ms`; slope angles accept `_rad` or `_deg`. Velocity vectors have `x_mps`, `y_mps`, `z_mps` components. Positions are ENU vectors with `x_m`, `y_m`, `z_m` or their length alternatives. Unknown keys, duplicate keys, aliases, anchors and explicit tags are rejected.

| Role | Required fields | Optional fields |
| --- | --- | --- |
| `atmosphere` | `role`, `origin_altitude_m` | unsigned `seed` (defaults to zero); `wind` sequence of `altitude_m` and `velocity`; `gust` mapping with `min`, `max`, `start_s`, `end_s`, `amplitude` |
| `terrain` | `role`, `min_x_m`, `min_y_m`, `max_x_m`, `max_y_m`, `origin_height_m`, `slope_x_rad`, `slope_y_rad`, `roughness_m`, `material` | none |

Terrain slope angles are converted to rise/run by tangent. Material names exactly match `SurfaceMaterialId`. The loader checks numerical ranges, strictly increasing wind altitudes, and finite terrain and atmosphere parameters.

## Binary role payloads

Both roles use required section 1, schema 1, inside the approved envelope. Every scalar below is little-endian and there is no padding.

- Atmosphere (role 1) starts with f64 origin altitude, u64 seed, u32 gust-present flag (0 or 1), and u32 wind count. Each knot contains four f64 values in altitude, east, north, up order. If present, the gust block contains 11 f64 values in min XYZ, max XYZ, start time, end time, and amplitude XYZ order.
- Terrain (role 2) contains eight f64 values in min X, min Y, max X, max Y, origin height, X rise/run, Y rise/run, and roughness order, followed by one u8 material ID.

The runtime enforces a 16 MiB per-pack limit. File-backed loading on Windows, Linux and macOS rejects path traversal, links in listed paths, and distinct names for the same opened file. In-memory loading snapshots caller-owned inputs before validation and hashing. Definitions are returned only after the full set passes validation.

## Commands and review

```text
dotnet run --project SimCli -c Release -- verify-configs configs/
dotnet run --project SimCli -c Release -- bake-configs configs/ artifacts/phase-1-packs
```

The verify command rebuilds twice and checks the packed set. Bake validates before writing, reads the staged output back through the runtime loader, then moves the staged directory into a new destination. `packs.txt` lists the complete set in ordinal path order for the caller to supply to `SimDef.LoadDirectory`. The CLI's no-argument replay entry point is preserved.

Independent review is pending.

## Verification

The Release build completed with zero warnings or errors. Release tests passed 28/28 and a fresh invariant artifact build passed 29/29. The suite recomputed the approved config digests and folds, round-tripped both role payloads, and rejected unsupported versions, malformed packs and invalid YAML. Format verification exited successfully with a workspace-loading warning. The eight isolated analyzer fixtures passed.

Both documented CLI commands printed one atmosphere, one terrain, and config identity 0x1bae951b230c7454 on Windows. The runtime loader rejected two different paths hard-linked to the same baked file. Linux and macOS file-identity implementations were not exercised in this checkout.

---
title: "MilSim conventions"
status: locked
last_verified: "2026-12-14"
sources:
  - "https://prng.di.unimi.it/xoroshiro128plus.c"
  - "https://prng.di.unimi.it/splitmix.c"
  - "CONTRACTS.md"
---

# MilSim conventions

## World, body and control signs

World coordinates are right-handed ENU with +X east, +Y north and +Z up. Altitude is positive up. Body coordinates are right-handed FRD with +X forward, +Y right and +Z down. Attitude maps FRD vectors to ENU with a unit quaternion. The level north-facing reference maps forward to north, right to east and down to negative world Z.

Use intrinsic ZYX Euler angles relative to that reference. The body-to-world rotation is `R0 Rz(yaw) Ry(pitch) Rx(roll)`, where `R0` is the north-facing mapping above. Positive yaw turns the nose right, positive pitch raises the nose and positive roll lowers the right wing. The corresponding positive body rates are r, q and p. Use the quaternion for integration.

| Quantity | Positive sign |
| --- | --- |
| Elevator command | Nose-up demand |
| Aileron command | Right-wing-down demand |
| Rudder command | Nose-right demand |
| AoA | `atan2(w, u)` for FRD air-relative velocity |
| Sideslip | `asin(v / speed)` for FRD air-relative velocity, with a guarded denominator and clamped ratio |

Surface-specific hinge conventions are converted at the actuator boundary.

## Coordinate-frame tests

Use unit vectors in FRD and compare the resulting ENU vectors component-wise with absolute tolerance `1e-12`. Angles in the fixtures are radians.

| Fixture | Expected mapping or sign |
| --- | --- |
| Level north-facing reference | Body forward maps to ENU (0, 1, 0), right to (1, 0, 0), and down to (0, 0, -1). |
| Yaw +π/2 from the reference | Body forward maps to east (1, 0, 0). |
| Pitch +π/4 from the reference | Body forward has positive world Z and remains in the north/up plane. |
| Roll +π/4 from the reference | Body right has negative world Z and remains in the east/down plane. |
| Combined yaw, pitch and roll | A non-axis-aligned FRD vector survives FRD → ENU → FRD within tolerance using the inverse of the same normalized quaternion. |

Keep renderer-specific axis and handedness conversion at the client boundary.

## Units and field names

Authoring YAML requires a unit suffix on each numeric physical quantity. Supported authoring suffixes include `_deg`, `_kw`, `_ms`, `_nm`, `_m`, `_mps`, `_m2`, `_rad`, `_kg`, `_n`, `_w`, `_s`, `_hz`, `_mhz`, `_ghz`, `_db`, `_dbw` and `_dbm`. Use `_k` for kelvin and `_kg_m3` for kilograms per cubic meter in authoring and runtime fields. Counts, IDs and version numbers are dimensionless. Validate before conversion and reject keys absent from the schema.

The asset compiler converts degrees to radians, kW to W, ms to s and nautical miles (`_nm`, exactly 1852 m per nautical mile) to m. Convert MHz/GHz to Hz and logarithmic authoring values to linear SI values using the field's quantity and reference. Power ratios use 10 log10 and field-amplitude ratios use 20 log10. dBW is relative to 1 W and dBm is relative to 1 mW. Bake and store physical quantities in linear SI. Use explicit unit suffixes in runtime names and SoA columns (`_m`, `_mps`, `_rad`, `_kg`, `_n`, `_w`, `_hz`, `_s`, `_lin` and compound units such as `_m2`). C# public members use PascalCase suffixes such as `RangeM`.

## Random streams

Use Xoroshiro128Plus 1.0 with the published 24/16/37 transition. Seed each stream exclusively with two successive SplitMix64 outputs from its deterministic stream seed. Keep stream state in `SimWorld` and reserve separate streams for each subsystem. Verify unsigned 64-bit wraparound and the exact output sequence in unit tests.

With SplitMix64 initial state `1`, the two state words are `0x910A2DEC89025CC1`, `0xBEEB8DA1658EEC67`. The first five Xoroshiro128Plus outputs derived from the reference sources are

- `0x4FF5BB8DEE914928`
- `0xF4BB636399EFC448`
- `0x676CE74BB045E184`
- `0x85A5E2153B0D8255`
- `0xCE7F0A02DE29BA2D`

[Blackman and Vigna’s xoroshiro128+ reference](https://prng.di.unimi.it/xoroshiro128plus.c) · [Vigna’s SplitMix64 reference](https://prng.di.unimi.it/splitmix.c)

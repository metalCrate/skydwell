# Phase 1A contracts handoff

The candidate adds the [world service contracts](../CONTRACTS.md#phase-1a-world-service-contracts) and [baked asset format](../CONTRACTS.md#phase-1a-baked-asset-format). Scope is specification and worked examples. Independent review is pending. The implementation sequence follows [Ticket 1A](../Tasks/PHASE_1A_CONTRACTS.md).

## Atmosphere examples

For a sea-level origin, no wind knots and gusts disabled, the reference outputs are below. Altitudes are geopotential inputs to the profile. To exercise the public API at a row's altitude, convert that altitude to geometric Z with `z = r*h/(r-h)`. Compare temperature within `1e-9 K`, density within `1e-8 kg/m³` and sound speed within `1e-6 m/s`.

| Altitude (m) | Temperature (K) | Density (kg/m³) | Speed of sound (m/s) |
| ---: | ---: | ---: | ---: |
| 0 | 288.15 | 1.225000018 | 340.293988026 |
| 11000 | 216.65 | 0.363917648 | 295.069493509 |
| 20000 | 216.65 | 0.088034685 | 295.069493509 |

A constant test double can return the sea-level values with ENU wind `(10, 0, 0) m/s` for all valid inputs. A vehicle moving east at 50 m/s then sees an air-relative velocity of `(40, 0, 0) m/s`. For a winds-aloft fixture, use knots at 0 and 2,000 geopotential meters with respective east velocities of 2 and 10 m/s; at 1,000 m the interpolated east velocity is 6 m/s. Repeat the query after unrelated samples to verify call-order independence.

## Terrain examples

Use a flat surface `HeightM = 0` and a slope `HeightM = 0.5*xM`, both with grass material and zero roughness. The flat normal is `(0,0,1)`; the slope normal is `(-1,0,2)/sqrt(5)`.

| Fixture | Origin and target (m) | Expected result |
| --- | --- | --- |
| Flat vertical | `(0,0,10)` to `(0,0,-10)` | Hit `(0,0,0)` at 10 m. |
| Flat level | `(0,0,10)` to `(100,0,10)` | Clear. Midpoint correction is below 0.001 m. |
| Flat long chord | `(0,0,5)` to `(20000,0,5)` | Occluded. Both endpoints are clear, but midpoint correction exceeds 5 m. |
| Slope vertical | `(4,0,6)` to `(4,0,0)` | Hit `(4,0,2)` at 4 m with the slope normal. |
| Slope clear | `(0,0,5)` to `(4,0,5)` | Clear. Minimum uncorrected clearance is 3 m. |
| Endpoint contact | `(4,0,6)` to `(4,0,2)` on the slope | Hit at the target, distance 4 m. |

## Pack and config identity vectors

These are complete 36-byte packs. Both use fixture role 65535, one required section with ID 1, schema 1, and a four-byte payload. The fixture reader accepts these packs and a production loader rejects their role.

```text
a.simdef
53 4b 59 44 45 46 0d 0a 01 00 00 00 ff ff 01 00 10 00 00 00
01 00 01 00 01 00 00 00 04 00 00 00 2a 00 00 00

b.simdef
53 4b 59 44 45 46 0d 0a 01 00 00 00 ff ff 01 00 10 00 00 00
01 00 01 00 01 00 00 00 04 00 00 00 07 00 00 00
```

| Input | SHA-256 of framed bytes | Folded `ConfigSetHash` |
| --- | --- | --- |
| `a.simdef` alone | `95ee2fee8696d1edad1bb8f586c3fa9e6c96943a11649bcd262acff145ddcff4` | `0x7249ccd054ec7f4a` |
| `b.simdef` listed before `a.simdef`; ordinal order is `a.simdef` then `b.simdef` | `77a7a229061ba781cd5910cd950fc77938e2b9eb806bce02be0a210cc656060f` | `0x3c162a03d529a8f5` |

For the first vector, prefix the file with count `00 00 00 01` and length `00 00 00 00 00 00 00 24`. For the second, start with count `00 00 00 02` and prefix each pack with that same length. Fold the digest by XOR of its four big-endian 64-bit words. Verification fixtures should also reject an unknown required section, an unsupported major, one-byte truncation and trailing bytes, and accept a future minor with a well-framed unknown optional section.

## Decisions for independent review

- Limit the initial dry-atmosphere envelope to 0–20 km geopotential altitude. The atmosphere implementation owns the gust field representation and must preserve deterministic query behavior.
- Keep terrain contact values in the local height field and place the curvature approximation inside LOS only.
- Keep pack envelope versioning separate from role payload schemas. The baker and service tickets define production payload fields before those roles can be enabled by the loader.

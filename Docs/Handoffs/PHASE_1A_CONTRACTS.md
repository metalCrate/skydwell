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

## Author response to independent review #31

All findings remain pending independent disposition. Review #31 confirmed the atmosphere and terrain examples, decoded both fixture packs, and checked both XOR folds. The following evidence makes the previously unchanged interfaces and digest calculation visible in the review input.

### Existing terrain API

The following declarations are from the existing terrain contract in `Docs/CONTRACTS.md`. The Phase 1A draft preserves them.

```csharp
public readonly struct TerrainRayHit
{
    public bool Occluded { get; init; }
    public Vec3d HitPosM { get; init; }
    public Vec3d HitNormal { get; init; }
    public double HitDistanceM { get; init; }
    public SurfaceMaterialId MaterialId { get; init; }
}

public readonly struct SurfaceSample
{
    public double HeightM { get; init; }
    public Vec3d Normal { get; init; }
    public SurfaceMaterialId MaterialId { get; init; }
    public double LocalRoughnessSigmaHM { get; init; }
}

public interface ITerrainService
{
    TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM);
    SurfaceSample SampleSurface(double xM, double yM);
}
```

### Existing replay framing

The existing Replay and scratch section specifies one SHA-256 digest framed by an unsigned 32-bit big-endian pack count and, for each pack, an unsigned 64-bit big-endian length and the complete pack bytes. The order is ordinal over unique, case-sensitive, slash-normalized relative paths. The digest is folded by XOR of its four big-endian 64-bit words. Phase 1A explicitly applies ordinal order even when the run configuration lists the packs in a different order.

The digest and fold were recomputed from the checked-in fixture bytes with Python's standard library. Run the following from the repository root. Its assertions pin both digests and folds as printed in the vectors table.

```python
import hashlib
from pathlib import Path
import re

handoff = Path("Docs/Handoffs/PHASE_1A_CONTRACTS.md").read_text(encoding="utf-8")
packs = {
    name: bytes.fromhex(hex_lines)
    for name, hex_lines in re.findall(r"^([ab]\.simdef)\n((?:[0-9a-f ]+\n){2})", handoff, re.MULTILINE)
}
expected = [
    (
        ["a.simdef"],
        "95ee2fee8696d1edad1bb8f586c3fa9e6c96943a11649bcd262acff145ddcff4",
        0x7249CCD054EC7F4A,
    ),
    (
        ["b.simdef", "a.simdef"],
        "77a7a229061ba781cd5910cd950fc77938e2b9eb806bce02be0a210cc656060f",
        0x3C162A03D529A8F5,
    ),
]
for paths, expected_digest, expected_fold in expected:
    frame = len(paths).to_bytes(4, "big")
    for path in sorted(paths):
        pack = packs[path]
        assert len(pack) == 36
        frame += len(pack).to_bytes(8, "big") + pack
    digest = hashlib.sha256(frame).digest()
    folded = 0
    for offset in range(0, 32, 8):
        folded ^= int.from_bytes(digest[offset:offset + 8], "big")
    assert digest.hex() == expected_digest and folded == expected_fold
    print(f"{digest.hex()}  0x{folded:016x}")
```

Observed output:

```text
95ee2fee8696d1edad1bb8f586c3fa9e6c96943a11649bcd262acff145ddcff4  0x7249ccd054ec7f4a
77a7a229061ba781cd5910cd950fc77938e2b9eb806bce02be0a210cc656060f  0x3c162a03d529a8f5
```

### Review scope

`Docs/Tasks/PHASE_1A_CONTRACTS.md` exists in Git from ticket commit `6b14a20fe43fa88e9ac07d9512ff60b03b9018f4`. Its acceptance gate covers the shared service APIs, the binary envelope, and config identity. Role-specific production payloads are subsequent service and baker work. The project rule in `AGENTS.md` requires independent sign-off; this author response records evidence for review.

## Independent approval

Pi using DeepSeek via OpenRouter approved the Phase 1A recheck of `0e9d1002da9c28b118b08d751164eb7d61bd513d` in Moldarium request #34. See the [independent report](review-34-a313ecfbf26747fc90953d02b60ee505.md). The reviewer accepted canonical pack ordering, reproducible hash evidence and the existing terrain declarations by inspection. The reviewer did not execute the verification script.

The ticket was added at `6b14a20fe43fa88e9ac07d9512ff60b03b9018f4`, a descendant of the review base `4d0f462a7682283fb42adb8bb5a1c294d8f16aa3`. Its inclusion as a new file in the review diff is expected.

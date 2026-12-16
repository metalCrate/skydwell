# Automated review

Commit: 33f19a8074eced1424543ea34ac501cbe5afad64

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

## Scope

Adversarial review of commit `33f19a8074eced1424543ea34ac501cbe5afad64` (Slice 3E-2: decoupled sensor/EW `.simdef` assets and body `RcsProfile`), covering the supplied diff and the related files in `SimCore`, `SimCli`, `SimTests`, and `Docs`.

## Findings

### 1. Medium — `RadarDefinition`/`RwrDefinition`/`EwPodDefinition` accept receiver roles that downstream kernels reject at runtime
`SimCore/RfDefinitions.cs:37,55,66` only call `ValidateReceiverSpec`, which checks that `rx.Role` is an enum value but not that it matches the asset role. A `role: radar` YAML with `receiver.role: one_way_intercept` (or a `role: rwr` with `two_way_radar`, or an EW pod receiver with the wrong role) bakes and passes `SimDef.Load`/`verify-configs`, but the consumer stages explicitly require matching roles:
- `SimCore/FrontEndReceiver.cs:123` and `SimCore/RfCulling.cs:196` require `TwoWayRadar` for radar evaluation/culling.
- `SimCore/FrontEndReceiver.cs:511` requires `OneWayIntercept` for RWR/ESM evaluation.

This produces accepted but unusable assets. `RadarDefinition` should require `TwoWayRadar`; `RwrDefinition` (and the EW-pod receiver used for intercept) should require `OneWayIntercept`.

### 2. Medium — Airframe transformations drop newly added `Rcs` and `SensorMounts`
`SimCore/AirframeDefinition.cs:142-157` (`WithGroundEffect`) and `:238-250` (`With` used by `WithPitchLimit`, `WithMass`, `WithoutControlSystem`) construct fresh `AirframeDefinition` instances and only preserve `GroundEffect`/`Gear`. The new `Rcs` and `SensorMounts` properties are silently lost. `SimDef.Load` currently hides the `WithGroundEffect` path by applying ground effect before sections 4/5, but `PerformanceSolver` (`SimCli/PerformanceSolver.cs:35,51,485,557`) clones loaded airframes through `WithPitchLimit`/`WithMass`/`WithoutControlSystem`, and any future derived airframe loses its RF metadata. Existing tests (`SimTests/AerodynamicTablesTests.cs:212-219`) already establish that these transformations are expected to preserve body metadata.

### 3. Medium — Required sensor-mounts section with zero-length payload is silently accepted
`SimCore/SimDef.cs:427-435` validates `flags`, `version`, and role for section `id == 5` but does not require `payload.Length >= sizeof(uint)` (at least the count field). Because `SimDef.Load` uses `!mountsSection.IsEmpty` as the section-presence test (`SimCore/SimDef.cs:235,251,265`), a corrupted pack declaring a required section 5 with length `0` leaves `mountsSection` empty and is accepted as if the section were absent. The contract format requires a `uint count`, so length `0` is malformed and should be rejected in `DefinitionPayload`, not skipped.

### 4. Low — Binary band masks and ECCM flags are not validated consistently
`SimCore/SimDef.cs:1178,1214` reads 4-byte raw values and casts them directly to `RfBand` (`enum : ushort`). The unchecked cast truncates high bits: a corrupted value such as `0x00010020` becomes `0x0020` (`X`) and passes `ValidateReceiverSpec`/`ValidateWaveform`. I confirmed the truncation behavior with a PowerShell C# cast experiment (`0x10001` to a `ushort` enum produced `1`). Also, `ReadReceiverSpec`/`ReadWaveformConfig` cast raw `uint` ECCM masks without checking for unknown bits, and `ValidateReceiverSpec` (`SimCore/RfDefinitions.cs:84`) does not mask-check `EccmFlags`. Binary parsing should read/validate exact widths (or round-trip check `(uint)(ushort)raw == raw`) and reject unknown ECCM bits.

### 5. Low — Empty sensor-mount `asset` path escapes baker exception contract
`SimCli/ConfigBaker.cs:1216` calls `SimDef.NormalizePackPath` directly on YAML text. For an empty string, `NormalizePackPath` calls `ArgumentException.ThrowIfNullOrEmpty` and throws `ArgumentException`, while `ConfigBaker.Bake`/`BakeDirectory` otherwise report malformed assets as `InvalidDataException` (and `BakeDirectory`'s catch at `SimCli/ConfigBaker.cs:53` only wraps `InvalidDataException`/`YamlException`). `verify-configs`/`bake-configs` therefore leak an unwrapped `ArgumentException` without the file-path context. The baker should wrap or validate paths uniformly as `InvalidDataException`.

### 6. Medium — Documentation parity and frozen binary layout are incomplete
The commit adds YAML keys `rcs`, `sensor_mounts`, `peak_rcs_m2`, and roles `radar`/`rwr`/`ew_pod`, but `Docs/AIRFRAME_SCHEMA.md:23-36` and `Docs/ORDNANCE_SCHEMA.md` do not list the new optional blocks, and there is no sensor YAML schema document for the three new roles. `Docs/CSHARP_MILSIM_RULES.md:176` requires canonical schema/docs updates when adding `.yaml` fields. Also, `Docs/CONTRACTS.md:1030-1033` claims the standalone role payload layout is frozen but only names `ApertureConfig + WaveformConfig + RfReceiverSpec + TrackerConfig`; it does not specify field order, widths, optional deception encoding, or the fact that `RfBand` is serialized as a 4-byte `uint` despite its C# `ushort` underlying type. Section 5's "length-prefixed UTF-8 `assetPath`" also does not state the prefix width (`uint` in the implementation).

### 7. Low — New tests do not exercise the new binary validation paths they appear to cover
`SimTests/SensorConfigTests.cs:285-287` truncates the radar pack by 4 bytes from the end; `DefinitionPayload` rejects this at the pack-level total-length check before any new section parser runs, so the new section length checks are not tested. `LegacyAssetsWithoutRcsOrMountsRemainCompatible` (`:239-251`) re-bakes the current YAML rather than loading a pre-change pack. The round-trip test (`:225-235`) does not assert mount offsets or `MountToBody` values, nor does any test verify that `ConfigBaker.VerifyDirectory`/`PublishDirectory` reject dangling mounts automatically despite the contract claim. The `SensorConfigTests` also do not test zero-length section 5, empty asset paths, or mismatched receiver roles.

## Verification evidence

Commands executed in the disposable snapshot (`C:/Users/PC/AppData/Local/Temp/moldarium-review-pqgd9ng1/worktree`):

- `ls -la && git log --oneline -5` → exit `128`; snapshot has no `.git` directory (`fatal: not a git repository`).
- `dotnet --info | head -30` → displayed SDK `9.0.302`; output began with `System.TypeInitializationException` from `Microsoft.DotNet.Installer.Windows.InstallerBase` (`NullReferenceException`).
- `dotnet build -c Release -m:1 -nodeReuse:false` → exit `1`; four `NuGet.targets(789,5): error : Value cannot be null. (Parameter 'path1')` errors, one per project.
- `dotnet restore -m:1 --nodeReuse:false -p:RestorePackagesPath=... -p:RestoreConfigFile=...` → failed with `NuGet.Configuration.ConfigurationDefaults` static initializer exception (`Value cannot be null (Parameter 'path1')`).
- `powershell -NoProfile -Command 'Add-Type ...; ([int]([E]([uint32]0x10001))).ToString()'` → exit `0`, output `1` (confirmed `uint -> ushort enum` truncation).

Tests/build could not be independently rerun because NuGet restore fails in this review environment before compilation; conclusions are based on static inspection plus the cast experiment. The prior outcome's claimed test counts and hashes were not independently reproduced.

```findings
[
  {
    "severity": "medium",
    "title": "Sensor definitions accept receiver roles that downstream RF kernels reject at runtime",
    "location": "SimCore/RfDefinitions.cs:37"
  },
  {
    "severity": "medium",
    "title": "Airframe transformations drop Rcs and SensorMounts metadata",
    "location": "SimCore/AirframeDefinition.cs:142"
  },
  {
    "severity": "medium",
    "title": "Zero-length required sensor mounts section is silently accepted",
    "location": "SimCore/SimDef.cs:427"
  },
  {
    "severity": "low",
    "title": "Binary band masks truncate uint-to-ushort bits and ECCM flags are not mask-validated",
    "location": "SimCore/SimDef.cs:1178"
  },
  {
    "severity": "low",
    "title": "Empty sensor mount asset path escapes as ArgumentException instead of InvalidDataException",
    "location": "SimCli/ConfigBaker.cs:1216"
  },
  {
    "severity": "medium",
    "title": "Schema documentation and frozen binary layout details are incomplete",
    "location": "Docs/CONTRACTS.md:1031"
  },
  {
    "severity": "low",
    "title": "Sensor config tests miss the new binary parser and mount metadata coverage they appear to provide",
    "location": "SimTests/SensorConfigTests.cs:285"
  }
]
```

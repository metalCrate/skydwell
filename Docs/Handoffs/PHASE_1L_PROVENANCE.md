# Phase 1L airframe provenance handoff

Airframe YAML now requires `meta.schema_version`, `meta.status`, `meta.sources` and `meta.estimates`. The baker validates the block and does not encode it, so packs, `ConfigSetHash` and replay digests are unchanged and `SimCore` is untouched. `calibrated` and `locked` also require at least one source, which the author added to the user's requirements. The three fixture files and the [schema reference](../AIRFRAME_SCHEMA.md) example carry synthetic `draft` blocks. Atmosphere and terrain assets have no `meta` yet. Tests are in [ProvenanceTests.cs](../../SimTests/ProvenanceTests.cs).

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 105/105 with all eight replay gates unchanged, and a fresh `SIM_INVARIANTS` build passed 106/106. Format verification, `verify-configs` (config set `0xff34a221fc8e9829`, unchanged) and the eight analyzer fixtures passed. CLI `run-airframe` reproduced the Phase 1D digest `ABB6C342268B12D99EC8B7B0515D1EC696343E02D61988ED15E2C497DE5EC04D` and the Phase 1E digest `6EAE6498578D344316B756E0A6F780A12C71B40E61502574AE3DEEA463A86712`. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.

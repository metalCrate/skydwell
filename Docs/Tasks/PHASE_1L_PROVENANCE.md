# Phase 1L — Airframe provenance

Require the `meta` block on airframe assets before real data is authored. Requirements from the user:

- Enforce `meta.schema_version`, `meta.status` (`draft`, `calibrated` or `locked`), `meta.sources` and `meta.estimates` in the strict YAML loader.
- Backfill `meta` on the existing synthetic airframe fixtures.
- Validate at bake time only. Keep provenance out of `SimCore` and `ConfigSetHash`, so replay digests stay unchanged and citation edits do not break replays.
- Update [AIRFRAME_SCHEMA.md](../AIRFRAME_SCHEMA.md) and request independent review.

The explicit fly-by-wire gain-multiplier assertion is left to F-16A calibration or the Phase 1 exit checks.

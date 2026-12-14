# Phase 2C — table aerodynamics, slice A

First of three slices the user approved on 2026-12-14 for the generic table-based representation of [ADR 0003](../adr/0003-aerodynamic-representations.md). B is the table format, validation, baking and interpolation; C is flight integration, moment transfer, diagnostics and flags.

- Add I_xz only (I_xy and I_yz stay zero), keeping the legacy calculation and replay digests unchanged.
- Make surface limits and performance diagnostics independent of stations.
- Add P-51D peak-roll regression coverage without changing its calibration.
- Synthetic tests only: no F-16 construction, calibration or data search.

# Phase 1K — Altitude and Mach thrust table

Add an optional thrust table to the approved fixed-step airframe, on synthetic fixtures. Requirements from the user:

- Store dimensionless thrust multipliers, at least 0 and allowed above 1, over strictly increasing altitude and Mach breakpoints.
- Evaluate by bilinear interpolation with edge clamping, without extrapolation.
- Default to a flat 1.0 when absent, leaving existing packs and replay digests unchanged.
- Keep one maximum-power table and apply its multiplier to the spooled thrust state.
- Test a curve that falls with Mach (propeller-like) and one that rises with Mach (ram-recovery, jet-like).
- Request independent review.

Part-power tables, fuel flow varying with flight condition and real aircraft data are separate work.

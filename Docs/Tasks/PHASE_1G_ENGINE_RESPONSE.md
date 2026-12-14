# Phase 1G — Engine response lag

Add an opt-in first-order throttle response to the approved fixed-step airframe.

- Delay thrust behind the commanded throttle with one time constant, seeded from the first tick's command.
- Extend airframe packs with the optional constant and preserve the behavior and bytes of packs without it.
- Keep the engine state in flight snapshots, scratch copies and state hashes.
- Check numeric thrust, first tick, throttle clamping, replay, invalid packs and warmed allocation before independent review.

Thrust variation with Mach and altitude, separate spool-up and spool-down rates, fuel-dependent mass and calibration are separate work.

# Phase 1J — Control laws

Add opt-in direct, stability-augmented and fly-by-wire control to the approved fixed-step airframe.

- Keep every gain, actuator slew rate, deflection limit and angle-of-attack and load-factor saturation limit in the airframe YAML and `.simdef` schema.
- Extend airframe packs without changing the behavior or bytes of packs that have no control block.
- Keep actuator, integrator and load-factor state in snapshots, scratch copies and state hashes.
- Check slew, gain scheduling, damping, load-factor tracking, the angle-of-attack boundary, replay, invalid packs and warmed allocation on synthetic fixtures.
- Request independent review.

Virtual Instructor (it needs an aim input), runtime mode switching, control compression, ground contact, the thrust table, `Ixz`, aerodynamic-center shift and calibration are separate work. The Mach 0.25 to 2.0 step-response exit gate belongs to calibration.

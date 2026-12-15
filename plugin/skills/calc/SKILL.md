---
name: calc
description: FRC mechanism maths for concepts and detail - drivetrain speed, arm and elevator ratios, holding torque, move times, gear and belt centre distances from the BTR Library. Use for any ratio, speed, torque, current or centre-distance question about an FRC robot.
argument-hint: "<question, e.g. \"arm 12 lb at 20 in, Kraken X60, 0.5 s for 90 deg\">"
---

# FRC calculations

Question: `$ARGUMENTS`.

Motor numbers: `${CLAUDE_PLUGIN_ROOT}/reference/motors.md`. Say which motor numbers you used and any current limit
assumed. Show the formula and the numbers in one or two lines, then the answer in inches, lb, seconds, and ratio
`N:1`. State assumptions (efficiency, how much of free speed you counted on).

## Formulas

Constants: g = 9.81 m/s², 1 in = 0.0254 m, 1 lb = 0.4536 kg (4.448 N), 1 N·m = 8.851 in·lbf.

**Drivetrain**
- Free speed (ft/s) = motor rpm ÷ ratio × π × wheel diameter (in) ÷ 12 ÷ 60.
- Expect about 80–85 % of that on the field. Typical swerve: 14–17 ft/s free.

**Elevator** (drum, sprocket or pulley of pitch radius r)
- Load force F = (carriage + payload mass) × g, minus any spring or counterweight.
- Torque at the output = F × r. Motor torque = output torque ÷ (ratio × efficiency × number of motors).
- Keep motor torque ≤ about 1/3 of stall torque. Speed = motor rpm ÷ ratio × 2πr; a loaded elevator gets about 70 %.
- Multi-stage continuous rigging: the top stage moves N × carriage speed and needs N × the force.

**Single-jointed arm**
- Holding torque at angle θ from horizontal = m × g × L_cg × cos θ (worst at horizontal).
- Ratio so the worst-case hold is ≤ 1/3 of the motors' combined stall torque:
  ratio ≥ 3 × m g L_cg ÷ (motors × stall torque × efficiency).
- Move time ≈ angle ÷ (0.7 × motor free speed ÷ ratio) + about 0.15 s to speed up and settle.

**Shooter / roller**
- Surface speed = rpm ÷ ratio × π × wheel diameter. Rollers usually run 1:1 to 3:1 on a Kraken X44 or NEO 550.

**Gears and belts at a real centre distance**
- 20DP: N1 + N2 = 40 × C (inches). Call `gear_pairs` with the distance to see what the BTR Library has.
- HTD5 / GT2: call `belt_options` with the distance (and the tooth counts, for an exact belt length).
- Chain (#25 or #35): pitch 0.25 in / 0.375 in; length in links ≈ 2C/p + (N1+N2)/2 + ((N2−N1)/2π)² × p/C, rounded
  up to an even number.

## Gearbox stages

For a big reduction, split it into stages of at most about 5:1 (gears) or 3:1 (belt), using tooth counts that
exist in the library (`search_library` "20dp gear", "htd5 pulley"). Multiply stage ratios for the total. Say the
real total, not the target.

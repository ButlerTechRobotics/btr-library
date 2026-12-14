# FRC motor numbers

Free speed, stall torque and stall current at 12 V, from the vendors' published curves. **Check the vendor's current
sheet before the numbers decide anything**: firmware (FOC on/off) and new revisions change them. Kraken X44 values
especially should be re-checked against WCP's sheet.

| Motor | Free speed (rpm) | Stall torque (N·m) | Stall current (A) | Notes |
|---|---|---|---|---|
| Kraken X60 | 6000 | 7.09 | 366 | trapezoidal commutation |
| Kraken X60 (FOC) | 5800 | 9.37 | 483 | needs Phoenix Pro |
| Kraken X44 | 7530 | 4.05 | 275 | smaller, 1.375" bolt circle |
| Falcon 500 | 6380 | 4.69 | 257 | out of production |
| NEO Vortex | 6784 | 3.6 | 211 | |
| NEO | 5676 | 2.6 | 105 | |
| NEO 550 | 11000 | 0.97 | 100 | intakes, light rollers only |

1 N·m = 8.85 in·lbf. Motor torque falls in a straight line from stall torque at 0 rpm to 0 at free speed.

## Rules of thumb (rough, for concepts)

- Run a mechanism's steady load at **no more than about 1/3 of stall torque** (after the ratio). More than that and it's
  slow and hot.
- Real top speed is about **80–85 %** of free speed for a drivetrain, about 70 % for an arm or elevator moving a load.
- Gearbox efficiency: about 90 % per gear stage, 95 % per belt or chain stage.
- Current limits (e.g. 40–60 A on a mechanism) cap torque below stall; say what limit you assumed.

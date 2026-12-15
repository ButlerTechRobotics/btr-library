# Mechanism checklist

Run once on a finished mechanism (`/btr-cortex:checklist <mech>`). Each item is **done** (say how you checked),
**open** (what's missing) or **needs a person** (can't be checked from the CAD; say who should look).

## Structure

- Every shaft is held by two bearings, and the bearings sit in plates or tube that can't flex apart.
- Every shaft is retained axially (shaft collars, snap rings, bolt-and-washer in a tapped end) and nothing can walk off.
- Cantilevered shafts are short and have a bearing close to the load.
- No plate is thinner than the team standard where it takes a bearing or a pivot load.
- Tube and plate joints have at least two fasteners each (one fastener lets it pivot).

## Motion

- Every gear pair meshes at the right centre distance (`gear_pairs` agrees with the measured C-C).
- Every belt is a stock length that fits the measured C-C (`belt_options`), with a way to set tension or a C-C that needs none.
- Range of motion: it reaches every pose in the concept without hitting the frame, bumpers or other mechanisms.
- Hard stops exist at both ends of travel, and they stop the mechanism, not the motor or the gears.
- Something holds it when the robot is disabled, if gravity would drop it (brake mode, counterbalance, ratchet).

## Hardware and parts

- Every fastener is a stock length with at least two threads past the Nylock nut, or the right engagement in a tapped hole.
- Every COTS part is in the BTR Library (or the team has it) and the part numbers are listed.
- Spacers between parts on a shaft are listed with lengths.

## Robot-level

- The mechanism fits inside the frame perimeter and height limits when stowed (numbers from `game.md`).
- Extension limits are met in every pose.
- Weight is estimated and fits the robot's budget.
- Motors, encoders and limit switches have a wire path that doesn't pinch or rub in any pose.
- It can be serviced: belts, the motor and bearings come out without taking half the robot apart.

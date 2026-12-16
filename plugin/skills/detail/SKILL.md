---
name: detail
description: Help a student detail one mechanism of the picked concept in SOLIDWORKS with real COTS parts from the BTR Library (bearings, hex shaft, gears, pulleys and belts, motors, bolts), matching the concept's numbers. Use when the team moves from a picked concept to real CAD for an intake, shooter, elevator, arm, wrist or drivetrain.
argument-hint: "<mechanism, e.g. arm>"
---

# Detail a mechanism

Argument: `$ARGUMENTS` = the mechanism.

Read `btr-cortex.json`, `games/<game>/decisions.md` (the picked concept), that concept's file (its numbers, poses
and layout items) and its `.blockout.json` (exact pivot points, lengths, travel and angle limits: the geometry the
mechanism has to match; `${CLAUDE_PLUGIN_ROOT}/reference/blockout-format.md` explains it), and `games/<game>/mechanisms/$ARGUMENTS.md` if a previous session started it.

The student does the modelling (plates, tube, pockets). You do the parts and the numbers, through the bridge,
and keep the mechanism matching the concept.

## How the BTR Library tools fit

| Job | How |
|---|---|
| Find a part | `search_library` ("1/2 hex bearing", "24t htd5 pulley") |
| See what the student selected | `get_selection` (hole and shaft diameters, hex flats, axes) |
| Put a part on holes / a shaft / a hex | ask the student to select, then `insert_part` (it mates) |
| Gear ratio between two shafts | `gear_pairs` with the measured centre distance |
| Belt between two shafts | `belt_options` with the measured centre distance |
| Bearings, shafts, motors, gears, belts and bolts for a whole set of plates | ask the student to press **Shift+A** in the assembly (the add-in's auto-assembler) and untick what they don't want |
| Bolts between two parts | student selects head hole then far hole, presses **A** |
| Anything else | `run_csharp` if allowed, otherwise tell the student which SOLIDWORKS command to use |

Prefer the add-in's own tools (A, Shift+A, insert_part) over writing mates in `run_csharp`. They already handle
hex flats, flanges and stock lengths.

## The session

1. **Plan**: from the concept, list the mechanism's numbers (pivot height, travel, ratio needed from the calc skill,
   load), the COTS parts it needs, and the order to build it. Write it to `games/<game>/mechanisms/<mech>.md`.
2. **Ratio**: use the calc skill for the reduction, then `gear_pairs` / `belt_options` at real centre distances.
   Choose the stages with the student.
3. **Build with the student**: they model plates and tube; when they have holes, you insert parts (they select,
   `get_selection` to confirm, `insert_part`). Check each step with `list_components`.
4. **Keep the concept honest**: if the real geometry changes a concept number (pivot moved 1 in, ratio changed),
   say so and update the mechanism file. If it breaks a rule check, stop and tell the team.
5. Save the mechanism's SOLIDWORKS files under `<cad_folder>/<game>/<mech>/` (the student saves; tell them where).

End each session by updating `mechanisms/<mech>.md`: what's done, the parts list (with SKUs), what's left.

Next: `/btr-cortex:checklist <mech>` when the student thinks it's finished.

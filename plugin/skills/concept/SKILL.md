---
name: concept
description: Build a rough robot concept from a brief as a BTR Blockout layout (side view, poses, rule limits) and work out reach, stow height, extension, speed, weight and cycle time against the game's rules. No CAD. Use after a brief has its questions answered, when the team wants to see and measure an idea.
argument-hint: "<name>"
---

# Concept: a rough robot you can measure

Argument: `$ARGUMENTS` = the brief's name.

The point is **numbers the team can compare**, fast, without CAD. A concept is a **BTR Blockout layout** (frame,
elevators, arms, intake, game piece, the targets, with named poses) that students open in Blockout and play with,
plus a Markdown report with the numbers. SOLIDWORKS comes later, in `/btr-cortex:detail`, after the team picks.

Read first:
- `btr-cortex.json`, `games/<game>/game.md`, `games/<game>/briefs/<name>.md`. If the brief still has open questions,
  stop and ask for answers (or "take the defaults").
- `${CLAUDE_PLUGIN_ROOT}/reference/work-folder.md` (the numbers block format and units)
- `${CLAUDE_PLUGIN_ROOT}/reference/blockout-format.md` (the layout file, coordinates, item types, how rules are checked)
- `${CLAUDE_PLUGIN_ROOT}/reference/motors.md`, and the calc skill's formulas for speeds and ratios.

## 1. Numbers first

Work out by hand, showing the arithmetic briefly in the report:
- **Each pose**: pivot and slide positions → the end effector's height above the carpet and distance past the frame
  edge. Compare with the target heights and the extension limit in game.md.
- **Stow**: the highest point of the robot with everything stowed, game piece included. Compare with the starting
  height, the max height and any obstacle clearance.
- **Frame perimeter** (inside or outside bumpers, whichever the rule uses).
- **Ratios and speeds** for each motorised joint (calc skill): drive free speed, elevator speed, arm swing time.
- **Weight**: a rough estimate by mechanism, against the limit.
- **Cycle time**: drive distance from game.md ÷ 80 % of drive free speed, plus each mechanism move, plus about 1 s
  to pick up and 0.5 s to score, unless the brief says otherwise.

## 2. Write the Blockout layout

Write `games/<game>/concepts/<name>.blockout.json` (format in blockout-format.md):
- `robot` from the brief's frame and drivetrain. `rules` `season: "custom"` with game.md's perimeter, extension,
  max height and starting height. Blockout measures extension from the **frame**: if game.md measures it from the
  bumpers, put the limit + the bumper thickness in `extension` (18 past the bumpers with 3.25 bumpers → 21.25) and say
  so in the report. Report extension past whatever the rule measures from.
- One item per mechanism, attached the way the real one is (arm on the elevator, claw and game piece on the arm):
  elevators with their stages, overlap and lift; arms with their length, pivot and angle limits (`sweep: true`);
  intakes as boxes or arms; the motors as `motor` items where they'll roughly sit. Put the game piece where the robot
  holds it (a `piece`, or a gray `box` for a box-shaped one) so it counts for height and extension.
- A `target` at each scoring spot from game.md (nearest legal reach, mid-height of the opening), labelled with the
  rule's range. A `refline` for any obstacle clearance the robot has to drive under.
- One pose per brief pose (`Stow` first, then intake and each score). Save the layout **in the stow pose** (each
  joint's `angle`/`ext` = its stow value), because that's how Blockout opens it.
- Colours: structure `gray`, elevator `blue`, arm and intake `orange`, game piece `yellow`, targets `purple`.

## 3. Measure it

```
python "${CLAUDE_PLUGIN_ROOT}/scripts/blockout_check.py" games/<game>/concepts/<name>.blockout.json
```

Compare every pose with your hand numbers. If they differ by more than about 0.5 in, find out why (a pivot in the
wrong frame, an angle sign, a child on the wrong parent, a limit clamping a pose) and fix whichever is wrong. Fix any
part over a limit, or keep it and mark the rule FAIL. If the stow pose breaks the starting height, find the nearest
fix with the checker (another start angle, no game piece, a lower pivot), add it as a pose named `Start (fix, ...)`,
and report both; don't change the brief's poses yourself. The checker's numbers are the ones Blockout will show.

## 4. Write games/<game>/concepts/<name>.md

1. One-paragraph summary, and the layout's file name with how to open it: **Blockout
   (https://butlertechrobotics.github.io/btr-blockout/) › File › Open .json**, then click a pose under the canvas.
2. The `numbers` block, exactly as work-folder.md shows, from the checker where it measures the value.
3. **Rule checks**: PASS / FAIL / CHECK with rule numbers from game.md.
4. **Poses**: a table: pose, joint values (angle, lift), end effector point and height, extension past the frame,
   robot height.
5. **Arithmetic**: the working from step 1, short.
6. **Layout**: the items (id, type, key sizes, parent, where it sits) so a later run can edit the layout.
7. **Risks**: the two or three things most likely to make it not work.

Report the numbers block and any FAIL to the user, and tell them to open the layout in Blockout to see it move. If
they change it in Blockout, they should save it with **File › Save .json** and put the downloaded file in place of the old one, then run
`/btr-cortex:concept <name>` again to re-measure and update the report.

Next: another `/btr-cortex:concept`, or `/btr-cortex:compare` once there are two or more.

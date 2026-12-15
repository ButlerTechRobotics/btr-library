---
name: concept
description: Build a rough "blocks and sticks" robot concept in SOLIDWORKS from a brief, show its poses, and work out reach, stow height, extension, speed, weight and cycle time against the game's rules. Use after a brief has its questions answered, when the team wants to see and measure an idea.
argument-hint: "<name>"
---

# Concept: a rough robot you can measure

Argument: `$ARGUMENTS` = the brief's name.

The point is **numbers the team can compare**, not a buildable robot. Blocks for the frame, tube, stages and
arms; no holes, no fasteners. Work the numbers out first, then build the blocks and measure to check them.

Read first:
- `btr-cortex.json`, `games/<game>/game.md`, `games/<game>/briefs/<name>.md`. If the brief still has open questions,
  stop and ask for answers (or "take the defaults").
- `${CLAUDE_PLUGIN_ROOT}/reference/work-folder.md` (the numbers block format and units)
- `${CLAUDE_PLUGIN_ROOT}/reference/solidworks-patterns.md` (the code you'll run)
- `${CLAUDE_PLUGIN_ROOT}/reference/motors.md`, and the calc skill's formulas for speeds and ratios.

## 1. Numbers first

Work out, showing the arithmetic briefly in the concept file:
- **Each pose**: pivot and slide positions → the end effector's height above the carpet and distance past the frame
  edge. Compare with the target heights and the extension limit in game.md.
- **Stow**: the highest point of the robot with everything stowed. Compare with the max height and any obstacle
  clearance.
- **Frame perimeter** (inside or outside bumpers, whichever the rule uses).
- **Ratios and speeds** for each motorised joint (calc skill): drive free speed, elevator speed, arm swing time.
- **Weight**: a rough estimate by mechanism, against the limit.
- **Cycle time**: drive distance from game.md ÷ 80 % of drive free speed, plus each mechanism move, plus about 1 s
  to pick up and 0.5 s to score, unless the brief says otherwise.

## 2. Build it in SOLIDWORKS

Check `solidworks_status`. `run_csharp` must be allowed; if it isn't, say the numbers are done and the blocks need
it (BTR pane › ⋯ › Claude bridge › Allow Claude to run code), and stop after step 3.

1. `new_document` with type `assembly`, then pattern 1 to save it as
   `<cad_folder>/<game>/concepts/<name>/<name>.SLDASM`.
2. Add blocks with pattern 2, one `run_csharp` call per block, in the robot coordinates the patterns file
   defines. Blocks that pivot, or carry a pivot, get a pivot hole (2b). Suggested colours: frame charcoal
   (0.1, 0.1, 0.1), bumpers 325 blue (0.04, 0.23, 0.75), mechanisms 144 orange (0.95, 0.42, 0.11), game piece
   yellow. Typical blocks: frame (bumper-to-bumper footprint, about 6" tall), each elevator stage, each arm, the
   intake, one game piece where the robot holds it.
3. Fix the frame and the structural blocks. Mate the moving ones with pattern 3: sliders (with their travel as a
   limit) and hinges (with their angle range as a limit). Measure the home pose to check nothing moved.
4. For each pose, set the limit mates' values with pattern 3b, then measure with pattern 4 and the arm-tip point.
   If the measurement disagrees with your hand numbers by more than about 1", find out why (a wrong pivot,
   a block put in the wrong place, a mate solved on the wrong side) and fix whichever is wrong.
5. Leave the assembly in the **stow** pose. Save it (`doc.Save3` in a short `run_csharp`, or ask the user to press Ctrl+S).

If a pattern fails, read the error, fix the snippet, and carry on. Tell the user what you changed so the patterns
file can be corrected.

## 3. Write games/<game>/concepts/<name>.md

1. One-paragraph summary.
2. The `numbers` block, exactly as work-folder.md shows.
3. **Rule checks**: PASS / FAIL / CHECK with rule numbers from game.md.
4. **Poses**: a table: pose, what moved (angle, lift), end effector height and reach, extension past the frame.
5. **Arithmetic**: the working from step 1, short.
6. **SOLIDWORKS**: the assembly path, the block list with their home centres and pivots, the mates and the names
   of their driving values (`D1@LimitDistance1` …) so a later run can pose it again, and which numbers were
   measured vs worked out by hand.
7. **Risks**: the two or three things most likely to make it not work.

Report the numbers block and any FAIL to the user.

Next: another `/btr-cortex:concept`, or `/btr-cortex:compare` once there are two or more.

---
name: brief
description: Turn a one-line robot idea into a brief with the numbers a concept needs (frame, mechanisms, target heights, poses) and the open questions. Stops for the team's answers before the concept layout. Use when a student pitches a robot idea for the current FRC game.
argument-hint: "<name> \"<one-line pitch>\""
---

# Brief: pin down one idea

Arguments: `$ARGUMENTS`. First word = short name (kebab-case, e.g. `tall-arm`). The rest = the pitch.

Read `${CLAUDE_PLUGIN_ROOT}/reference/work-folder.md`, `btr-cortex.json`, and `games/<game>/game.md` (if it's
missing, say to run kickoff first and stop). Read `ideas.md` if the pitch refers to an idea group.

## Write games/<game>/briefs/<name>.md

1. **Pitch**: the user's words.
2. **Strategy**: what it scores, from where, in a typical cycle (pick up → drive → score).
3. **Frame**: size (inches, inside bumpers), drivetrain type (swerve or tank), wheel size.
4. **Mechanisms**: each one with its job, type (elevator, single-jointed arm, wrist, telescope, turret, shooter,
   intake), and rough size. Say where each pivot or slide sits on the robot (X forward, Y up, from the frame centre at
   the floor).
5. **Poses**: named positions the concept will show: `stow`, `intake`, one per scoring target, `endgame` if needed.
   For each: what moves where (arm angle, elevator lift) and what it must reach (target height and distance from
   game.md).
6. **Targets to check**: stow height under the max (and under obstacles), extension within the limit in every pose,
   frame perimeter within the limit.
7. **Defaults I picked**: every number you chose yourself, each with a one-line reason.
8. **Open questions**: what the team must decide (numbered). Keep it to the questions that change the geometry.

Use `${CLAUDE_PLUGIN_ROOT}/reference/motors.md` only for a rough motor count. Ratios belong in concept.

## Stop

Show the open questions and **stop**. Don't start the concept until the user answers them or says "take the
defaults". When they answer, update the brief (move answers into the sections, clear the questions).

Next: `/btr-cortex:concept <name>`.

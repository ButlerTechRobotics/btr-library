# BTR Cortex (Claude Code plugin)

FRC robot concepts for Butler Tech Robotics (teams 144 and 325), in the spirit of
[Cortex](https://github.com/JosephTLockwood/Cortex), which does this in Onshape. Claude reads the game, pins down an
idea, and lays out a rough robot as a **BTR Blockout** layout (frame, elevator, arm, game piece, targets, named poses)
that students open in [Blockout](https://butlertechrobotics.github.io/btr-blockout/) and play with. It measures reach,
height and extension in every pose with Blockout's own maths, and works out speeds, weight and cycle time, so the team
can compare ideas without spending time in 3D CAD.

After the pick, it helps detail each mechanism in SOLIDWORKS with the BTR Library's COTS parts, through the
**BTR Library add-in's Claude bridge** (an MCP server on your own PC).

## Install

1. Concepts need only Python 3. For detail work, install the BTR Library add-in, then turn on the bridge in the BTR
   pane: **⋯ › Claude bridge › On**, then **Copy Claude Code setup command** and run it in a terminal.
2. In Claude Code:
   ```
   /plugin marketplace add ButlerTechRobotics/btr-library
   /plugin install btr-cortex@btr
   ```
3. Open Claude Code in your robot folder and run `/btr-cortex:setup`.

## The flow

| Step | Command | Makes |
|---|---|---|
| 1 | `/btr-cortex:setup [team]` | `btr-cortex.json`, a readiness check |
| 2 | `/btr-cortex:kickoff <game> [manual]` | `games/<game>/game.md` (every number that shapes the robot), `ideas.md` |
| 3 | `/btr-cortex:brief <name> "<pitch>"` | `briefs/<name>.md` with defaults and open questions, then stops for answers |
| 4 | `/btr-cortex:concept <name>` | `concepts/<name>.blockout.json` (open in Blockout), `concepts/<name>.md` with its numbers and rule checks |
| 5 | `/btr-cortex:compare` | a side-by-side table; after the team picks, `decisions.md` |
| 6 | `/btr-cortex:detail <mechanism>` | real CAD with BTR Library parts, `mechanisms/<mech>.md` |
| 7 | `/btr-cortex:checklist <mechanism>` | the checklist result in `mechanisms/<mech>.md` |
| any | `/btr-cortex:calc <question>` | ratios, speeds, torque, gear/belt/chain centres |

Every step writes plain Markdown in the work folder, so students can read, edit and commit it. See
`reference/work-folder.md`.

## Status (0.2.0, 2026-12-15)

Concepts moved from SOLIDWORKS to BTR Blockout. `scripts/blockout_check.py` follows Blockout's code and matched
Blockout's own chips on the test elevator-arm layout in every pose. Not yet run as real slash commands: setup,
kickoff, brief, concept (new version), compare, detail, checklist, calc. Motor numbers in `reference/motors.md` should
be checked against the vendors' current sheets.

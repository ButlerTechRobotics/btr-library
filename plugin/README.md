# BTR Cortex (Claude Code plugin)

FRC robot concepts in SOLIDWORKS, for Butler Tech Robotics (teams 144 and 325). It's a SOLIDWORKS take on
[Cortex](https://github.com/JosephTLockwood/Cortex), which does the same for Onshape. Claude reads the game, pins
down an idea, builds a rough block robot in SOLIDWORKS with its poses, and measures reach, stow height and cycle
time so the team can compare ideas. After the pick, it helps detail each mechanism with the BTR Library's COTS
parts.

It drives SOLIDWORKS through the **BTR Library add-in's Claude bridge** (an MCP server on your own PC). Nothing
goes through a browser.

## Install

1. Install the BTR Library add-in, then turn on the bridge in the BTR pane: **⋯ › Claude bridge › On**, then
   **Copy Claude Code setup command** and run it in a terminal.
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
| 4 | `/btr-cortex:concept <name>` | a block robot in SOLIDWORKS with poses, `concepts/<name>.md` with its numbers and rule checks |
| 5 | `/btr-cortex:compare` | a side-by-side table; after the team picks, `decisions.md` |
| 6 | `/btr-cortex:detail <mechanism>` | real CAD with BTR Library parts, `mechanisms/<mech>.md` |
| 7 | `/btr-cortex:checklist <mechanism>` | the checklist result in `mechanisms/<mech>.md` |
| any | `/btr-cortex:calc <question>` | ratios, speeds, torque, gear/belt/chain centres |

Every step writes plain Markdown in the work folder, so students can read, edit and commit it. See
`reference/work-folder.md`.

## Status (0.1.0, 2026-12-14)

Written, not yet run end to end. Concept geometry uses the bridge's `run_csharp` tool with the snippets in
`reference/solidworks-patterns.md`, which haven't run in SOLIDWORKS yet. The plan is to replace them with bridge
tools (`add_block`, `set_pose`, `measure`) once they're proven. Motor numbers in `reference/motors.md` should be
checked against the vendors' current sheets.

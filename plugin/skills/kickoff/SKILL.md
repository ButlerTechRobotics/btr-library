---
name: kickoff
description: Turn an FRC game (manual, field drawings, kickoff notes) into games/<game>/game.md with every number that shapes the robot, plus numbered robot idea groups in ideas.md. Use at kickoff or when the team needs the game rules summarised for robot design.
argument-hint: "<game folder, e.g. 2027> [path or URL to the game manual]"
---

# Kickoff: read the game

Arguments: `$ARGUMENTS`. The first word is the game folder name (usually the year). Anything after it is where the
manual is.

Read `${CLAUDE_PLUGIN_ROOT}/reference/work-folder.md`. If there's no `btr-cortex.json`, run the setup skill's step 1
first.

## Sources

- Use what the user gives you: a PDF or text in the folder, a URL, or notes they paste.
- If you need to download anything (manual PDF, field drawings), **ask first**, saying the file name, where it's
  from, and roughly how big. Save downloads in `games/<game>/source/`.
- Read the robot rules (construction, size, extension), the game piece, the field elements you score in, and
  endgame. Don't summarise the whole manual.

## game.md

Write `games/<game>/game.md`. Every number has a rule or page reference, in inches:

1. **Game in one paragraph**: what scores, how, how long the match is.
2. **Robot limits**: frame perimeter, starting height, max height, extension past the frame perimeter (and from which
   sides), weight, bumper rules that change the footprint. Quote the rule number for each.
3. **Game piece**: shape, size, weight, how it's picked up (floor, station, both).
4. **Scoring targets**: each one's height from the carpet, opening size, distance from where a robot can stand.
   These become the concept's reach targets.
5. **Endgame**: what it is, heights, what the robot must hold.
6. **Field obstacles**: anything a robot drives under or over, with clearances (sets max stow height).
7. **Points**: a small table of what's worth what, so ideas can be ranked.

Mark anything you inferred rather than read as *(check)*.

## ideas.md

Write `games/<game>/ideas.md`: 4 to 8 numbered **idea groups** (e.g. "1. Low and fast: floor intake, shoot from
range", "2. Tall elevator, score top only"). Each group has:
- one line on the strategy,
- the mechanisms it needs,
- the numbers from game.md that make it hard (a target height, an extension limit),
- what it gives up.

Don't pick one. That's the team's job.

Set `"game"` in `btr-cortex.json` to this folder.

Next: `/btr-cortex:brief <name> "<one-line pitch>"` for each idea the team wants to look at.

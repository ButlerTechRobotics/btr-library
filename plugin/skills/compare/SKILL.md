---
name: compare
description: Side-by-side table of the current game's robot concepts from their numbers blocks and rule checks, then record the team's pick in decisions.md. Read-only until the team picks. Use when there are two or more concepts to choose between.
argument-hint: "[concept names...]"
---

# Compare concepts

Read `btr-cortex.json`, `games/<game>/game.md`, and `games/<game>/concepts/*.md` (only the names in `$ARGUMENTS`
if any were given). Take each file's `numbers` block and rule checks. Don't re-derive numbers, and don't open
SOLIDWORKS.

## The table

One column per concept, one row per number in the numbers block, plus:
- **Rule checks**: count of FAIL and CHECK, naming the failed rules.
- **Scores**: which targets it can reach (from the poses table).
- **Risks**: the top risk from each file.

Mark the best value in each row in **bold** where "best" is obvious (lower cycle time, more margin under a limit).
Show `?` for missing values and say which concept needs re-running.

Under the table: three or four sentences on the real trade-offs (e.g. "tall-arm scores top but fails stow height
under the stage by 2 in"). Don't recommend unless asked. The team picks.

## After the team picks

Only when the user says which concept they're going with: append to `games/<game>/decisions.md` a dated entry
with the pick, the reasons they gave (their words), the runners-up and why not, and the path to the concept file and
its SOLIDWORKS assembly.

Next: `/btr-cortex:detail <mechanism>` for each mechanism of the picked concept.

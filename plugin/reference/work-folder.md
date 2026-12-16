# The work folder

Every skill reads and writes plain files in the team's **work folder**: any folder with a `btr-cortex.json` in it,
usually the robot's git repo. Skills hand work to each other only through these files, so a student can open, edit
or commit any step.

```
btr-cortex.json                 team, current game, where SOLIDWORKS files go (made by /btr-cortex:setup)
games/<game>/game.md            the rules that shape the robot (made by kickoff)
games/<game>/ideas.md           numbered idea groups from kickoff
games/<game>/briefs/<name>.md   one robot idea with its numbers and open questions (brief)
games/<game>/concepts/<name>.md the rough robot: numbers block, rule checks, poses (concept)
games/<game>/concepts/<name>.blockout.json   the rough robot as a BTR Blockout layout with its poses (concept)
games/<game>/decisions.md       what the team picked and why (compare)
games/<game>/mechanisms/<mech>.md  detail notes and the checklist result for one mechanism (detail, checklist)
<cad folder>/<game>/<mech>/            SOLIDWORKS files for a detailed mechanism
```

## btr-cortex.json

```json
{
  "team": 325,
  "game": "2027",
  "cad_folder": "CAD"
}
```

- `team`: 144 or 325 (or any team number).
- `game`: the season's folder name under `games/`. Kickoff sets it.
- `cad_folder`: relative to the work folder (or an absolute path, e.g. a shared drive). Skills create subfolders in it.

## The numbers block

`concepts/<name>.md` must start its numbers with this fenced block, so `compare` can read them. Inches, pounds, seconds.
Leave a value out rather than guess; write `?` if it's unknown.

````
```numbers
frame_in: 27.5 x 27.5
frame_perimeter_in: 110
stow_height_in: 30
max_height_in: 58
max_extension_in: 11
reach_score_in: 46
reach_floor: yes
drive_free_speed_fps: 15.1
est_weight_lb: 112
cycle_s: 9.5
motors: 4 drive (Kraken X60), 2 elevator (Kraken X60), 1 arm (Kraken X44), 1 intake (Kraken X44)
```
````

Rule checks go below it as a list, each `PASS`, `FAIL` or `CHECK` with the rule's number from `game.md`.

## Units

People, files and Blockout layouts: **inches**, pounds, seconds, degrees. The SOLIDWORKS API: **metres** and radians
(1 in = 0.0254 m).
The bridge tools already report inches; convert only inside `run_csharp` code.

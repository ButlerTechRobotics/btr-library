# BTR Blockout layout files

Concepts are BTR Blockout layouts: https://butlertechrobotics.github.io/btr-blockout/ (one-page web app, the team's
own). Claude writes the `.json`; students open it with **File › Open .json** and drag the joints, try the poses and change it.
Read from Blockout's `index.html` (sampleDoc, normalizeItems, worldM, elevCaps/elevBodies, shapes, computeChecks), and
checked on 2026-12-15 by opening the test elevator-arm layout in Blockout: its chips matched
`scripts/blockout_check.py` in every pose.

## Measure before you hand it over

```
python "${CLAUDE_PLUGIN_ROOT}/scripts/blockout_check.py" <layout>.blockout.json
```

It runs Blockout's own maths (no browser) and prints, for the layout as saved and every pose: robot height,
extension past the frame (front/back, and left/right from `lat`/`wid`), the parts that break a rule, and where each
arm tip, held game piece and elevator top is. `--json` for the same numbers as JSON. Four-bar linkages are skipped.

## The document

```json
{
  "v": 1,
  "name": "elevator-arm (2027)",
  "robot": { "moduleType": "mk5n", "moduleKit": "none", "moduleLong": "length", "length": 27.5, "width": 27.5,
             "bumper": 3.25, "bumperBottom": 2, "bumperH": 4.25, "railBottom": 1.63, "railH": 2, "wheelD": 4,
             "drive": "swerve", "module": 5 },
  "rules": { "season": "custom", "perimeter": 120, "extension": 18, "height": 84, "startHeight": 48 },
  "items": [ ... ],
  "poses": [ { "id": "pStow", "name": "Stow", "joints": { "elev": 0, "arm": 90 } } ]
}
```

- `robot`: `length` × `width` is the **frame** (inside bumpers), in inches. `drive`: `swerve` or `tank`. Swerve
  `moduleType`: `mk5n`, `mk5i`, `x2i`, `x2t`, `generic` (`module` = its square size). Keep the other numbers as shown
  unless the brief says otherwise. The frame tube's top is `railBottom + railH` = **3.63 in** off the carpet.
- `rules`: `season` `"custom"` for numbers from our game.md (Blockout also knows `"2026"` and `"2025"`).
  `perimeter` = max frame perimeter, `extension` = max reach past the **frame** perimeter, `height` = max height
  (0 = none), `startHeight` = max starting height. Blockout draws all four and colours its chips by them.
- `poses`: `joints` maps an item id to an arm angle (degrees) or an elevator lift (inches). Blockout clamps them to
  the item's limits, so a pose outside the limits silently shows the limit. Keep pose values inside them.
- Ids: short unique strings (`elev`, `arm`, `intake`). Every item needs `id`, `type`, `view: "side"`, `label`,
  `color` (`red orange yellow green blue purple gray ink`), `parent` (`null` or an id), `x`, `y`.

## Coordinates

Side view, inches. **x forward from the frame's centre, y up from the carpet.** The frame's front edge is at
x = length/2. `lat` = the part's centre side to side (+ = left), `wid` = its width side to side; the top view is
drawn from those, and Blockout checks left/right extension with them.

**Children** (`parent` set) give `x`, `y` in the parent's own frame and move and turn with it:
- on an **arm**: x runs along the arm from the pivot, y across it. The arm's tip is (`length`, 0).
- on an **elevator**: the elevator's own frame (x across its centre, y up from its bottom) moved up by the lift.
  A child at y = 18.4 sits 18.4 in above the elevator's bottom when stowed and rides up with the full lift.

## Item types

| type | fields | origin / notes |
|---|---|---|
| `arm` | `length`, `thick`, `angle`, `min`, `max`, `zero`, `sweep` | origin = pivot. Angle 0 = forward (+x), 90 = straight up, negative = down. `zero` turns the zero line, `dir: -1` reverses it. `sweep: true` draws the arc. Joint. |
| `elevator` | `stages`, `w`, `h`, `overlap`, `ext`, `minExt`, `rig`, `carriage`, `carH`, `limitLift`, `maxTravel`, `rot` | origin = bottom centre of the fixed stage. `h` = each stage's length. Max lift = (stages − 1)·(h − overlap), plus (h − carH) with a carriage; `limitLift` + `maxTravel` cap it lower. `rig`: `cascade` (all move together) or `continuous` (top first). `ext` = current lift. Children ride the full lift. Joint. |
| `box` | `w`, `h`, `rot` | origin = lower-left corner, rotates about it. Frame-mounted structure, intakes, claws. |
| `circle` | `d`, `kind` (`wheel` `roller` `pulley`) | origin = centre. |
| `motor` | `model` (`x60` `x44` `vortex` `neo550`), `orient` (`end` = circle, `side` = rectangle), `d`, `len`, `rot` | x60: d 2.36, len 3.1. x44: 1.73, 2.4. vortex: 2.36, 2.6. neo550: 1.38, 2.2. |
| `piece` | `d` | game piece, a circle. Counts for the rules only when it has a parent (held). For a box-shaped piece use a gray `box`. |
| `linkage` | four-bar: `l1 l2 l3 dx dy angle min max branch` | the checker skips it; prefer arms. |
| `target` | `size` | a crosshair at a scoring spot. Doesn't count for the rules. |
| `refline` | `orient` `h`/`v` | a height or distance line (uses `y` or `x`). |
| `text` | `text`, `size` | a note. |

Optional on any part: `hidden`, `guide` (drawn but not counted). Field elements (`type: "field"`) come from
Blockout's own field library; don't write them by hand. Use `target`/`refline` for our game's targets instead.

## How Blockout checks the rules

- **Perimeter**: 2·(length + width) of the frame.
- **Extension**: the furthest point of any counted part past the frame edge, front or back (side view), left or
  right (from `lat` ± `wid`/2). From the **frame**, not the bumpers. If game.md measures from the bumpers, set
  `rules.extension` to the limit + the bumper thickness so the chip turns red at the right place, and subtract the
  bumper thickness from the measured numbers when you report them.
- A box-shaped game piece reaches further than its centre when the arm is tilted: 3.5·(cos θ + sin θ) for a 7 in
  cube. Model it as a `box` on the arm, centred on the tip, so the checker counts its corners.
- **Height**: the highest point of any counted part, at least the bumper and frame tops.
- Chips are green, amber within 1 in of a limit, red over it. `startHeight` is drawn as a dashed line but has no chip:
  compare the stow pose's height with it yourself (the checker flags the saved layout and any pose named stow or start).

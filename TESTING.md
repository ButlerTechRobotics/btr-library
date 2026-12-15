# BTR Library: SOLIDWORKS test checklist (toward 0.4.0)

Work top to bottom: later sections depend on earlier ones (insert must work before mating, mating before the
auto-assembler). Tick boxes as you go and write what went wrong under any failure. If SOLIDWORKS crashes, grab the
newest `.log` in `%LOCALAPPDATA%\SolidWorks\CXPD\<session>\`: the `<AD5>` lines show the last API calls.

## 0. Setup

- [ ] Close SOLIDWORKS.
- [ ] Build: `dotnet build src\BtrLibrary.csproj -c Release`, with no errors.
- [ ] If the folder moved since the last register, run `scripts\install.bat` as administrator.
- [ ] Tools > Options > Default Templates has a **part** template set (hardware generation needs it).
- [ ] Start SOLIDWORKS. Task Pane shows the **BTR** tab. Tools > Add-Ins lists BTR Library.

## 1. Basics (already shipped, re-check)

- [ ] Tree shows Vendor > Category > Part. Search `24t`, `kraken`, `hex bearing`, `1/2` vs `.5` gives sensible hits.
- [ ] Theme: ⋯ > Theme > Light / Dark / Auto all repaint correctly in the real pane.
- [ ] ⋯ > Sync downloads missing STEP files (watch for vendor URL failures). Re-sync skips existing files.

## 2. Insert (the crash fix: test this first)

- [ ] New assembly > close the Begin Assembly panel > search `24t` > **Insert**. No crash; the part is at the origin and selected.
- [ ] The first insert of a STEP part converts it (cached in `_converted`). A second insert of the same part is fast.
- [ ] Your assembly window stays active the whole time. No other window flashes or takes focus.
- [ ] Double-click a part, and select + **Enter**: both insert.
- [ ] Configuration picker: pick a non-default config and insert it. The right config goes in.
- [ ] Drag from the tree into the graphics area places the part.
- [ ] In a **part** doc, Insert makes a derived body.
- [ ] One Ctrl+Z removes the insert.

## 3. 3D preview

- [ ] Selecting a part with no cached mesh shows the thumbnail + **LOAD 3D** (it must NOT build on selection).
- [ ] LOAD 3D builds it, and the pane stays visible (doesn't auto-hide).
- [ ] Rotate / pan / zoom / double-click reset work.
- [ ] Preview an **assembly** (e.g. a motor).
- [ ] ⋯ > Build 3D previews completes. ⋯ > Export previews for sharing writes files to `manifest/previews`.

## 4. Mate on insert (Geo / Mater)

Make a test plate: a box with a 0.201" hole, a 1.125" hole, and a separate 1/2" hex shaft part. Put both in an assembly.

- [ ] Click a hole's cylindrical face > insert a bearing. It's concentric, and the flange is on the face next to your click.
- [ ] Click the hole's **edge** instead. Same result.
- [ ] Ctrl+click 3 holes > Insert. You get 3 mated copies.
- [ ] Click a round shaft > insert. Concentric only, and it still slides.
- [ ] Click one hex flat > insert a hex-bore gear. It's centred, turned to match, and slides.
- [ ] Ctrl+Z undoes the whole insert in one step.
- [ ] **If parts land offset or rotated:** suspect geometry space (`Geo.ChooseSpace`, part space vs assembly space).
  Note whether the plate component is moved or rotated from its origin, and test both.

## 5. A-key part search (QuickInsert / Hotkeys)

- [ ] Mouse over the graphics area, press **A**. The popup opens at the cursor.
- [ ] Type `20t gear`, use ↑ ↓, press Enter. It inserts.
- [ ] With a hole selected first, the part gets mated.
- [ ] Pressing A while typing in a sketch, the FeatureManager, or a dialog does NOT open the popup.
- [ ] ⋯ toggle turns hotkeys off and on.

## 6. Bolts, nuts, spacers (Fasteners / Hardware)

Two plates with lined-up 0.201" (#10) holes, with and without a gap between them.

- [ ] Select the head-side hole, then the far hole, then press A. The top line is a #10-32 screw of a stock length.
- [ ] Enter inserts the screw + Nylock, mated. With the gap, a spacer is generated to fit.
- [ ] `_btr-hardware` in the library folder gets the generated parts. A second run reuses them.
- [ ] Try #8-32 and 1/4-20 holes. Ctrl+click several head holes to do a row.

## 7. Motors (Motors)

A plate with a 2" bolt circle mount (and a 1.375" one).

- [ ] Select the centre hole + one bolt hole > A. The list shows Kraken X60 / Falcon / NEO / Vortex (or X44 for 1.375").
- [ ] Pick one. It sits on the face, centred, and its bolt holes line up with yours.

## 8. Gears and belts (Gears / Belts)

Two parallel 1/2" hex shafts at a known centre distance (e.g. 1.5" = 60 teeth total for 20DP).

- [ ] Click a flat on each > A. The gear pairs listed add up to 40 × C.
- [ ] Pick one. Both mount hex-mated and coplanar, and they still slide together.
- [ ] Belt lines appear (e.g. 24T+24T HTD5). Picking one adds pulleys + a generated belt around their flanges.
- [ ] Check the belt part isn't fighting its mates (no over-defined or red mates after rebuild).

## 9. Auto-assembler (Shift+A)

A two-plate gearbox: matching bearing holes, a motor mount, bolt holes through both plates, plates apart by a gap.

- [ ] **Shift+A** shows a plan card: motor, bearings, hex shaft, gear/belt line, screws + spacers.
- [ ] Untick something > Enter. It builds everything else, mated.
- [ ] One Ctrl+Z undoes the whole build.
- [ ] Shafts are flush with both plates' outer faces. Bearings are on the outer faces.
- [ ] Library parts already in the assembly are skipped (not treated as plates).

## 9b. Claude bridge

- [ ] ⋯ › Claude bridge › On. The status line shows `http://127.0.0.1:47115/mcp`. Restarting SOLIDWORKS keeps it on.
- [ ] Copy setup command, run it in a terminal, restart Claude Code. `/mcp` shows btr-solidworks connected with 9 tools.
- [ ] Ask Claude for the SOLIDWORKS status. It names the active doc, and the pane's status line shows "Claude: …".
- [ ] Select two holes, then ask Claude what's selected (diameters in inches) and to put a 1/2" hex bearing in them. Both go in mated, and one Ctrl+Z removes them.
- [ ] Ask for gear pairs at 1.5". The list matches the A-key popup.
- [ ] With a dialog open in SOLIDWORKS, a tool call waits and then reports "busy". It doesn't hang or crash.
- [ ] run_csharp is refused until "Allow Claude to run code" is ticked (warning dialog), then works (e.g. count the faces of the active part).
- [ ] New access token → Claude gets 401 until it's set up again.

## 9c. BTR Cortex plugin

Needs 9b working and "Allow Claude to run code" ticked. Use a scratch robot folder (e.g. `Documents\cortex-test`).

- [ ] Install from this checkout: in Claude Code, `/plugin marketplace add C:\Users\ayden\Downloads\btr-library\btr-library`,
  then `/plugin install btr-cortex@btr`. `/help` lists the 8 `/btr-cortex:` commands.
- [ ] `/btr-cortex:setup 325` makes `btr-cortex.json`, and every readiness line is ✓ (or gives a fix that works).
- [ ] Skip kickoff for now: write a short `games/test/game.md` by hand (frame perimeter 120", max height 60",
  extension 12", one target at 48"), set `"game": "test"`, then `/btr-cortex:brief tall-arm "elevator plus a short arm, scores at 48 in"`.
  It stops with open questions; say "take the defaults".
- [ ] `/btr-cortex:concept tall-arm`. **This is the big test of the snippets in `plugin/reference/solidworks-patterns.md`:**
  - [ ] Pattern 1: the new assembly saves under `CAD\test\concepts\tall-arm\`.
  - [ ] Pattern 2: block parts get made without a window flashing, land at the right place, and get their colours. Your assembly window stays active.
  - [ ] Pattern 3: an arm swings the right way for a positive angle (lifts when pointing forward). **If it goes the wrong way, write that down**: the matrix needs transposing.
  - [ ] Pattern 4: measured heights match the hand numbers to within about 1".
  - [ ] Ctrl+Z undoes one block or one pose at a time.
  - [ ] `concepts/tall-arm.md` has the numbers block, rule checks, poses table and block list.
- [ ] Make a second concept, then `/btr-cortex:compare` gives a table and doesn't write `decisions.md` until you pick.
- [ ] `/btr-cortex:calc "arm 10 lb at 18 in, 2 Kraken X60"` gives a sensible ratio with the working shown.
- [ ] Optional: `/btr-cortex:detail arm` on a real plate assembly (it should use insert_part / gear_pairs, and tell you when to press A or Shift+A).

## 10. Release

- [ ] Bump `<Version>` in `src\BtrLibrary.csproj` to 0.4.0.
- [ ] `scripts\release.ps1` builds the installer. Install it on a clean PC (or uninstall the dev registration first) and repeat §2.
- [ ] `scripts\release.ps1 -Publish` (with the AydenLo17 gh account). The old version shows "Update available".

## Notes / failures

(write here as you test)

- 2026-12-14, §9 auto-assembler, one plate + one bearing hole: parts went in with no mates. Cause: plate faces read at
  planning time went stale once parts were added. Fixed in 32cd866 (persistent face IDs + mate log). Mates then
  worked, but the flange floated: the WCP bearing's relief groove hid the flange underside, and one plate gave no
  outer side. Fixed in b3788de (shoulder search past the groove, flange on the side facing the viewer).
  **Retested: bearing seated correctly.**

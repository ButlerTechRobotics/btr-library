# BTR Library — SOLIDWORKS 2026 add-in

FRCDesignLib-style COTS parts library for Butler Tech Robotics (FRC teams 144 and 325).
A SOLIDWORKS task pane where students search vendor parts and insert them into assemblies.
Part of the BTR app set (BTR Blockout, BTR Calc, BTR Lighten; ButlerTechRobotics GitHub org).
Naming standard: app "BTR <Name>", repo `btr-<name>` → this is **BTR Library** / `btr-library`.

## Layout

```
src/
  BtrLibrary.csproj   SDK-style, net48, x64. References SOLIDWORKS interop from SwApiDir.
  SwAddin.cs          ISwAddin entry point, COM registration (HKLM Addins + HKCU AddInsStartup), task pane setup
  LibraryPane.cs      Task pane UI (WinForms, owner-drawn): header, search, tree, details card, sync, options menu
  Theme.cs            BTR palette (light/dark), embedded fonts, BtrHeader/BtrButton/Card/FieldHost/SectionLabel controls
  LibraryIndex.cs     Scans library folder: Vendor\Category[\Sub]\Part.(SLDPRT|SLDASM|STEP) + optional .meta/.png sidecars
  LibrarySync.cs      Downloads parts listed in library.json from vendors into the library folder (skips existing)
  Inserter.cs         SOLIDWORKS API: STEP→native conversion (cached in _converted), insert into assembly / part
  Geo.cs              Assembly-space geometry: Round/Flat/Hex from components and from the selection (Space = comp transform)
  Mater.cs            Mates: into a hole (concentric + shoulder), onto a shaft, hex-on-hex (2 flat coincidents), bore on axis
  Hardware.cs         ScrewSize table; generates SHCS / Nylock / spacer / hex shaft parts into <library>\_btr-hardware
  Fasteners.cs        Bolt plan from head hole(s) + far hole/face: grip → stock length, nut, gap spacer
  Motors.cs           MotorKind table (bolt circles); mount = centre hole + bolt hole; mates motor by finding its ring
  TubeFrame.cs        Box tube along layout sketch lines: card, corners (L/T trims), mates, records
  TubeCheck.cs        Out-of-date check for those tubes (records vs the sketch now) and Update
  TubeWatch.cs        Runs TubeCheck after assembly rebuilds / document switches (events start a timer)
  PlateSketch.cs      Plate from a closed sketch outline: loops → part (fully defined sketch) → placed and held
  SketchPatterns.cs   Shift+A in a sketch: motor bolt patterns, gear/belt/chain axle pairs at exact C-C (floating, internally defined)
  QuickInsert.cs      A-key popup (search + context lines from the selection) and Search.Norm (1/2 = .5 = 0.500)
  AutoAssembler.cs    Shift+A: scans plate holes → plan card (motors, bearings, hex shafts, screws) → build in one undo
  Gears.cs            20DP gear families by bore (hex/SplineXS/Falcon/8mm key), C-C pair finder, build (hex mates + coplanar)
  Belts.cs            Pulley catalogue (HTD5/GT2, width, bore), exact belt length/C-C math, options, build (pulleys + generated belt)
  Chains.cs           Sprocket catalogue (#25/#35, hex/SplineXS/Falcon/8mm key bores), whole-link chain options, build (+ generated chain)
  Lighten.cs          BTR Lighten pocket engine (port of btr-lighten pockets.js, GEOS → Clipper2): walls, rib patterns, spokes, fillets, FitArcs
  LightenSw.cs        Lighten in SOLIDWORKS: read the selected flat face (loops → 2D frame), sketch pockets on it, one through-all cut
  LightenCard.cs      Lighten settings card with live 2D preview (click a hole to drop its wall)
  Hotkeys.cs          WH_KEYBOARD thread hook on SW's UI thread; acts only when the assembly graphics view has focus
  Preview3D.cs        3D preview: Mesh, MeshCache (%LOCALAPPDATA%\BtrLibrary\Previews), ModelViewer (software z-buffer renderer)
  Bridge.cs           Claude bridge: MCP server (HTTP on 127.0.0.1:47115/mcp), BridgeTools.cs = its tools, BridgeHost.cs = start/stop
  Support.cs          Settings (HKCU\Software\BtrLibrary), thumbnails, natural sort, icons, embedded assets
  Assets/             brand_10/15/20.png, icon_*.png, Fonts/*.ttf (Barlow, SIL OFL). Embedded with LogicalName = file name.
plugin/               BTR Cortex Claude Code plugin (skills + reference); .claude-plugin/marketplace.json lists it
manifest/library.json Team parts list (copied next to the DLL at build). 355 parts: WCP gears/pulleys/sprockets/bearings/chain + motors, PDH/PDP 2.0, Limelights.
scripts/              release.ps1 (build + installer + GitHub release), install.bat / uninstall.bat (dev RegAsm), New-FrcLibrary.ps1
installer/            BtrLibrary.iss (Inno Setup 6)
```

## Build / install / test loop

1. **Close SOLIDWORKS first.** It locks `BtrLibrary.dll`; builds fail or silently don't take effect otherwise.
2. Build Release (Visual Studio 2026, or `dotnet build src\BtrLibrary.csproj -c Release`, or MSBuild via vswhere).
   Output: `src\bin\Release\net48\BtrLibrary.dll` (+ SolidWorks interop DLLs copied alongside).
3. Register once per folder location: run `scripts\install.bat` **as administrator** (needs HKLM).
   Re-run only if the build output path changes (folder moved). Rebuilding in place needs no re-register.
4. Start SOLIDWORKS 2026 → Task Pane → BTR tab. Crash logs: `%LOCALAPPDATA%\SolidWorks\CXPD\<session>\`
   (the `.log` lists `<AD2> LOAD_ADDIN` lines and an `<AD5>` recent-API-call trace on crashes).

Releases: `scripts\release.ps1 [-Publish]` → `dotnet build` + Inno Setup (`installer\BtrLibrary.iss`) →
`dist\BTR-Library-Setup-<ver>.exe` (+ `gh release create v<ver>`). Version = `<Version>` in the csproj. The installer
goes to Program Files and runs the same RegAsm /codebase; `Updates.CheckAsync` (Support.cs) reads GitHub
releases/latest and the pane shows "Update available". CI can't build: the SOLIDWORKS interop DLLs only exist on a
SOLIDWORKS PC (they ship inside the installer from api\redist, but aren't committed).

Machine: Windows 11, SOLIDWORKS 2026 SP5.2 at `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS`,
two monitors (144 and 96 DPI), Avast installed.

## Hard-won rules (don't regress these)

- **`Environment` is ambiguous** with `SolidWorks.Interop.sldworks.Environment`. Always write `System.Environment`
  in files that `using SolidWorks.Interop.sldworks;`.
- **Interop references must be `<Private>true</Private>`** (copy local). SOLIDWORKS 2026 doesn't GAC them, so RegAsm
  fails with "Could not load SolidWorks.Interop.swpublished" otherwise.
- **Never switch or close the user's active window during an insert.** Opening the part visibly and then closing it
  while active crashed SOLIDWORKS (null active doc in ClearSelectionsNotify). Open/convert files inside
  `using (Hidden(app))` (DocumentVisible false), re-activate the user's doc with `EnsureActive` (only if it changed),
  and close temp docs *after* the user's doc is active again.
- **Never use `IFace2.GetTessTriangles`/`GetTessNorms` on a hidden document.** They read the display tessellation, which a
  never-shown doc doesn't have → access violation in slduiu (`GetTessTriangleCount`), crashed SW 2026-11-18. Use the
  kernel tessellator `IBody2.GetTessellation(null)` → `ITessellation` (facets → fins → vertices), as in `Inserter.AddBody`.
- **Never sketch in a hidden new document.** `DocumentVisible(false)` + `NewDocument` + SketchManager calls crashed
  SOLIDWORKS 2026 (RPC_E_SERVERFAULT in CreateCenterRectangle, then a crash dump, 2026-12-14). Generated parts
  (Hardware.Ensure) are built in a visible window with `DisplayWhenAdded = false`. The user's doc is re-activated
  before the temp part is closed. Opening EXISTING files hidden (insert, STEP conversion, previews) is fine.
- **Close documents by full path, and never close the last open document from an external probe.** `CloseDoc(GetTitle())`
  silently left a new part open, and `OpenDoc6` on a file that is already open threw RPC_E_SERVERFAULT. Closing the
  only open document from another process hung SOLIDWORKS until it was killed (twice on 2026-12-15). Probes must check
  that an assembly is open first, and code should reuse `GetOpenDocumentByName(path)` before calling OpenDoc6.
- **Open existing files hidden when the add-in edits them.** A visible `OpenDoc6` of an existing generated part, made
  inside Shift+A's build, crashed SOLIDWORKS with an access violation (2026-12-15). Opened hidden, the same file takes
  a new configuration fine.
- **`Activator.CreateInstance("SldWorks.Application")` attaches to a SOLIDWORKS that is already running.** It only
  starts a separate copy when none is running. On 2026-12-15 a probe that meant to start its own copy hid the user's
  window and built in their session (and would have called ExitApp on it). A probe that wants its own copy must first
  check `Process.GetProcessesByName("SLDWORKS")` is empty and refuse otherwise. Stop that copy afterwards: it lingered
  after ExitApp.
- All SOLIDWORKS API calls happen on the UI thread (task pane event handlers). Background threads only for file IO / HTTP.
- `DisplayWindowFromHandlex64` hosts the WinForms control — no COM-visible UserControl needed.
- Theme must match the BTR web apps (CSS vars in btr-calc `index.html`): charcoal bar `#181818`, 325 blue `#0b3bbf`,
  144 orange `#f26a1b`, accent `#e85d12`; dark variants in `Palette.DarkMode`. Fonts: Barlow / Barlow Condensed;
  brand strip PNGs pre-rendered from the BTR logo SVG with Big Shoulders Display. Theme setting: auto/light/dark.

## Parts data

- WCP CAD links follow `https://wcproducts.info/files/frc/cad/<SKU>.step` (verified on the steel hex bore gear page).
- `ButlerTechRobotics/btr-calc` has `wcp-parts.json` with ~500 WCP SKUs — likely source for generating many more
  library.json entries (spot-check the URL pattern on other product types first).
- Display names: `<N>T [Rounded Hex|Pocketed|Pocketed MotionX] Steel Gear (<SKU>)` — category already says 20DP / hex bore.
- Vendor CAD is linked, not redistributed (sync downloads straight from the vendor).
- Repo: github.com/ButlerTechRobotics/btr-library (public, `main`). Sync's default list is the raw `main` URL
  (`Settings.DefaultManifestUrl`); offline it falls back to the library.json next to the DLL. Push with the AydenLo17
  account (BTR org admin); the default gh account AydenL-3S only has read access to the org.
- WCP entries were generated from btr-calc `wcp-parts.json` (2026-09-30 data) on 2026-11-18, keeping only SKUs whose
  `wcproducts.info/files/frc/cad/<SKU>.step` answered HTTP 200. That pattern does NOT work for belts (no CAD) or the
  Kraken motors at lowercase .step (they're at uppercase `WCP-0940.STEP`; URLs are case-sensitive). No official SystemCore CAD yet (2026-11-18). In this Git Bash, curl can't do HTTPS (returns 000); use PowerShell Invoke-WebRequest.
- Names with `"` or `/` (e.g. `1/2" Hex`): Sync writes the file as `1-2in Hex` and puts `name=` in the .meta so the
  tree shows the real name.

## Status (2026-11-18)

- Builds and loads in SOLIDWORKS 2026 (log shows `BtrLibrary.DLL ... 0.2.0.0 NET`).
- First insert attempt crashed → fixed with the hidden-doc change in Inserter.cs; **needs re-test**:
  new assembly → close the Begin Assembly panel → search `24t` → Insert.
- 3D preview (Inserter.GetPreviewMesh: hidden open → IBody2.GetTessellation → cached mesh). Kernel-tessellation path verified working in SW (2026-11-18). Not yet tested: assemblies, Build/Export/Sync-previews flow in SW.
  **Never build a preview on selection**: converting a STEP steals focus and an unpinned task pane auto-hides. Selection
  shows a cached mesh or the thumbnail + "LOAD 3D" button; ⋯ → "Build 3D previews" does all missing ones; pane calls
  TaskpaneView.ShowView afterwards (ReShow). Cache format v2 = gzip + 16-bit positions (~11x smaller, ~20 KB/gear).
- Preview cache `%LOCALAPPDATA%\BtrLibrary\Meshes`, file name = SHA-1 of part file bytes (+ config hash) → portable.
  WCP STEP downloads are byte-identical across PCs (verified). ⋯ → "Export previews for sharing" copies them to
  `manifest/previews` (shipped next to DLL via csproj); Sync fetches `<manifest url>/previews/<hash>.mesh` or the local
  folder (optional `"previews"` in library.json). Sync can only key previews for config "" (no SW API on the sync thread).
- Not yet verified on real hardware: STEP sync download, STEP conversion, drag-and-drop into graphics area,
  insert-into-part, dark mode in the real task pane.

## FRCShaper-style tools (added 2026-12-07, NOT yet tested in SOLIDWORKS)

Modelled on frcshaper.org's guides (auto-assembler, part search, bolts, motors). Builds clean; all of it is untested
against the real API, so expect to debug these first:
- **Geometry space.** Assumed: IFace2 geometry (from a component's part doc, or from an assembly-context selection)
  is in the component's part space → moved with comp.Transform2 (Space). Geo.ChooseSpace checks the click point
  against both spaces and keeps the one that lies on the face. If mates land in odd places, check this first.
- **Assembly-context entities.** Part faces → comp.GetCorresponding(face). Selected entities used as-is. Pointers are
  live (no persist refs); if a mate fails after earlier mates in the same run, try refreshing them.
- Mates via CreateMateData/CreateMate (concentric, coincident, parallel). Hex = two ANTI_ALIGNED flat coincidents
  (sits in a corner of the clearance, ~0.1 mm off centre). Hole vs shaft = inner/outer loop of the adjacent flat.
- Hardware is generated with FeatureExtrusion2 on the first RefPlane (Front) of the default part template, in a
  visible NewDocument (see the hidden-sketch rule above). Needs a default part template set in Tools > Options.
- Hotkeys swallow A / Shift+A only when GetFocus() is the active assembly's ModelView HWND (or a child) and no
  sketch is open. Toggle: Settings.Hotkeys (⋯ menu).
- Auto-assembler skips components whose path is in the library folder; "outer" face = the hole end facing away
  from the centroid of all holes. Shafts are flush with both plates' outer faces. Not done (FRCShaper has them):
  sprockets/chain, folders, previews, motor flip, bolt length editing, standoffs (tapped holes: see Bolt placement).
- **Gears** (Gears.cs): pairs where CdTeeth1 + CdTeeth2 = 40·C ± 0.15 (CdTeeth = "Nt Center Distance" from the
  description, else N). Families prefer Aluminum, then plain over pocketed/MotionX, wide over thin. Auto-assembler
  pairs every two parallel motor/shaft axes 0.4–8" apart (never motor-motor); driving side = motor, else the shaft
  nearer a motor; default = smallest gear on the driving side. Gears are hex-mated (pinions: concentric to the
  mount's middle hole) and coplanar via their furthest-along-axis faces; NOT positioned axially, NOT tooth-phased,
  no gear mate. Coincidental distances can produce extra gear lines — the user unticks them.
- **Belts** (Belts.cs): L = 2C·cosφ + π(r1+r2) + 2φ(r2−r1), sinφ = (r2−r1)/C, pitch r = N·p/2π (HTD5 p=5, GT2 p=3 mm);
  C for a length by bisection (verified: 24T+24T HTD5 60T → 90.000 mm). Stock = multiples of 5 teeth (assumption —
  check the team's vendors); accept measured C − belt C in [−0.005", +0.020"]. 9 mm if any fits, else 15 mm. Belt
  part = Hardware.Belt: two nested arc+tangent loops (pitch −0.57/+1.0 mm HTD5, −0.38/+0.8 GT2) extruded to width, made
  at the MEASURED C so two concentric mates (belt inner arcs ↔ pulleys' biggest convex round = flange) don't fight;
  then seated in pulley A's groove (Belts.Groove = the two flange faces looking at each other, belt width + ≤4 mm apart).
  PlacePair re-collects geometry after EditRebuild3 (mates move parts, and CompGeo is a snapshot).
- **Chains** (Chains.cs, added 2026-12-15): pitch radius p/(2·sin(180°/N)), length via Belts.Length, whole links (even
  preferred, odd = "+ half link"), same C window as belts. SplineXL plate sprockets are skipped (they need a hub). Chain
  Options must physically fit (Chains.Fits): tooth tips (p·(0.6+cot(180°/N))/2) clear by 0.05" and 120°+ wrap on the
  small sprocket; belts: flanges (pitch r + 0.1") clear by 0.03" and 100°+ wrap. Motor-side wheels are centred on
  Geo.MainAxis (the axis most round faces share), not the smallest bore round: a SplineXS bore has no round bore,
  only off-centre root fillets (sprocket landed off-centre, 2026-12-15). Chain
  part = Hardware.Chain: two bands of side plates (pitch ± plate height/2), the measured tooth-plate thickness apart,
  seated either side of sprocket A's teeth (Chains.TeethPlate = two faces looking away, ~tooth thickness apart).
- **Axial placement on a motor** (Gears.NearPlate): distance mate from the plate's inner face to the part's OUTERMOST
  face toward it (a hub if it has one), flipped if it lands on the wrong side. Using the nearest face failed for pulleys
  (the hub went through the plate, 2026-12-15). Pulleys/sprockets line up by groove/tooth plate (PlacePair planeFace),
  gears by their end faces.
- **Plan card drives**: one PairJob per motor/shaft pair holding DriveKinds (Gears, Belt, Chain), each with only the
  options that fit (Room check), sorted by ratio. The card shows a row per pair: tick, kind dropdown, option dropdown.
  The target ratio picks the closest option of each row's kind (blank = biggest reduction); gears are the default kind.

## Claude bridge (added 2026-12-14, verified inside SOLIDWORKS 2026-12-15, all but mate-to-selection)

Verified 2026-12-15 by calling 127.0.0.1:47115 with the HKCU token: 401 without it, initialize, tools/list (9 tools),
solidworks_status, list_components, get_selection, search_library, gear_pairs, belt_options, new_document and
insert_part (bearing at the origin; the argument is `part`, a library path or exact name, not a search). On this PC
the `claude` CLI isn't installed (desktop app only), so the pane's setup command can't run here: btr-solidworks was
added straight to `~/.claude.json` › mcpServers (type http, url, Authorization header).
run_csharp verified the same day through the connected tools (return value, log, C# 5 compile errors). It now makes
the document that was active before the code ran active again: closing a window the code opened let SOLIDWORKS
activate the window behind it, and a concept block went into the wrong assembly.


Goal: a SOLIDWORKS version of JosephTLockwood/Cortex, which builds rough FRC robot concepts in Onshape by driving the web
page through Claude in Chrome. A desktop app can't be driven that way, so the add-in serves MCP itself.
- `Bridge.cs`: MCP over Streamable HTTP (JSON responses only, no SSE, no sessions) on a plain `TcpListener` at
  127.0.0.1:47115/mcp. It doesn't use HttpListener because http.sys wants an admin URL ACL. It checks the Host
  (127.0.0.1/localhost, against DNS rebinding), Origin and bearer token (`Settings.BridgeToken`, made on first use).
  GET/DELETE return 405. JSON uses `JavaScriptSerializer` (System.Web.Extensions): arrays come back as `object[]`.
- `BridgeTools.cs`: the tool list. SOLIDWORKS calls go through `onUi` (BridgeHost: `pane.BeginInvoke` plus a 2-minute
  wait, then a TimeoutException that says the command still runs later). Calculators and search run on the bridge thread.
  `insert_part` reuses `Inserter.Insert`, so all the hidden-doc rules apply. `run_csharp` compiles with CodeDom on the
  bridge thread (C# 5 only) and runs on the UI thread. It needs `Settings.BridgeCode`, which the menu sets after a
  warning dialog.
- `BridgeHost.cs`: start/stop, attached in `SwAddin.ConnectToSW`. Menu: ⋯ › Claude bridge.
- `tests/BridgeTest`: a console app that hosts the bridge without SOLIDWORKS (app = null, UI calls run inline) on port
  47116, token `test-token`. Use it to test the protocol with Invoke-WebRequest. Verified 2026-12-14: initialize,
  202 for notifications, tools/list, batch, parse error, unknown method, 401/403/405, search/gears/belts, and
  run_csharp return/log/compile-error/exception.
- Concepts live in BTR Blockout now (see the Cortex section); the bridge serves detail work.

## BTR Cortex plugin (added 2026-12-14; concepts moved to BTR Blockout 2026-12-15)

**Split of jobs (decided 2026-12-15):** concepts are BTR Blockout layouts, not SOLIDWORKS. Blockout
(ButlerTechRobotics/btr-blockout, one `index.html` on GitHub Pages) exists so the team doesn't spend 3D CAD time on
rough ideas. BTR Library is for physical CAD of the robot's parts: gearboxes, Lighten, belts and chain, bolt
placement and the like.

`plugin/` is a Claude Code plugin (`btr-cortex`), listed by the repo-root `.claude-plugin/marketplace.json` (marketplace
`btr`, so `/plugin install btr-cortex@btr`). Skills: setup, kickoff, brief, concept, compare, detail, checklist, calc.
They hand off through Markdown files in the team's work folder (`plugin/reference/work-folder.md`: `btr-cortex.json`,
`games/<game>/game.md`, `ideas.md`, `briefs/`, `concepts/<name>.md` with a fenced `numbers` block that compare reads,
`concepts/<name>.blockout.json`, `decisions.md`, `mechanisms/`). Our own skills, modelled on Cortex's flow, not copied.
- /concept writes the Blockout layout (format: `plugin/reference/blockout-format.md`, read from Blockout's code) and
  measures it with `plugin/scripts/blockout_check.py`, a Python port of Blockout's worldM / elevBodies / shapes /
  computeChecks. Extension is from the FRAME edge (as Blockout does). Verified 2026-12-15: the test elevator-arm layout
  opened in Blockout (localStorage `blockout.doc` = `{doc, libId}` and reload; Blockout's script is a module, so its
  functions aren't reachable from page JS) and its chips matched the checker in all poses (49.5 / 39.6 / 69.6 in tall,
  0 / 9.5 / 11.3 in extension). Blockout has no start-height chip; the checker flags it.
- Installed on the dev PC through `~/.claude/settings.json` (`extraKnownMarketplaces.btr` = directory source pointing
  at this repo, `enabledPlugins["btr-cortex@btr"]`; no `claude` CLI here). Not yet run as real slash commands: setup,
  kickoff, brief, concept (Blockout version), compare, detail, checklist, calc.
- SOLIDWORKS work (detail, checklist) goes through the bridge tools. `plugin/reference/solidworks-patterns.md` keeps
  the run_csharp snippets that ran in SOLIDWORKS 2026-12-15 (block parts, pivot holes, slider/hinge mates with limit
  mates, posing through the limit mates' D1 values because Transform2 is undone by the rebuild once mated, measure).
  Robot axes there: +X forward, +Y up, +Z left, origin = frame centre on the floor (same as Blockout's x/y, lat = Z).
- Next: run the skills as slash commands; a "layout → SOLIDWORKS skeleton" step for detail if the team wants it;
  motor numbers in `plugin/reference/motors.md` need checking against vendor sheets.

## McMaster hardware (added 2026-12-15, verified in SOLIDWORKS)

`manifest/hardware.json` (copied next to the DLL) lists the team's McMaster hardware, read from mcmaster.com on 2026-12-15:
- 18-8 stainless button head screws (92949A), 18-8 nylon-insert locknuts (91831A) and aluminum round spacers (92510A/92511A),
  for 8-32, 10-32 and 1/4-20
- for each: head, nut and spacer sizes, plus every stock length's part number

`McMaster.cs` loads the file and overwrites ScrewSize's head, nut and spacer sizes with the real ones.
`Hardware.McScrew`/`McNut`/`McSpacer` make one configurable part per size in `_btr-hardware`:
- a configuration per stock length, e.g. `2.5in (92949A277)`
- custom properties PartNo, Description, Vendor and Material on each configuration
Fasteners picks the shortest stock screw that reaches through the nut and the nearest stock spacer. #4-40 falls back to
the generic generated hardware. Verified 2026-12-15: Shift+A on the test gearbox built 9/9 items, 18 parts, 4 bolts.
mates.log has `step:` lines before each risky call in the auto-assembler build; when SW crashes, the last line names the call.

## Bolt placement (added 2026-12-15, verified in SOLIDWORKS 2026-12-16)

A popup with one selection (Bolting.cs): a flat face → "Bolt the holes in this face", a screw-size hole → "Bolt this hole".
- Bolting.Holes: concave rounds of every non-library part. Holes already filled by library parts (AutoAssembler.Fills) are left out.
- PlanStack walks the coaxial holes behind the head hole, past same-size clearance holes (plate → box tube → plate), and stops at a tapped hole.
- Fasteners.PlanTapped handles a tapped hole: blind or through, at least 1.5×major of thread when there's room, no nut.
- A gap spacer is added only between two different parts.
- The card is a tick tree grouped by hardware. Build is one undo ("BTR Bolts").
- Verified on scratchpad Bolt Test: 2× through box tube with locknut, one with a 1/2" gap spacer, one 5/8" into a blind tapped hole, all mated.

Rules learned building it:
- **AddComponent5 ignores ConfigName when the part is already loaded.** Inserter.AddFile sets `ReferencedConfiguration` afterwards and rebuilds once.
- **IComponent2.GetCorresponding(face) returns null when the part's active configuration differs from the component's.** Geo.Collect shows the component's configuration first (0/5 → 5/5 faces mapped).
- **Hardware.EnsureConfig asks the loaded copy first** (`GetConfigurationByName`). Asking the file on disk while the part was loaded and changed missed existing configurations, so a run tried to re-add them, couldn't save the read-only part and dropped those bolts. A loaded read-only copy is made writable before a genuinely new length is saved.
- **BridgeHost.OnUi catches exceptions on the UI thread** and rethrows them on the bridge thread. Otherwise a run_csharp exception showed WinForms' unhandled-exception dialog inside SOLIDWORKS.

## Box tube and the A popup's tools (added 2026-12-16, verified in SOLIDWORKS)

- **Box tube** (Hardware.BoxTube): type `2x1 x 24` (or `box tube 1x1x1/8 x 12`) in the A popup.
  - Lines are offered for each wall (1/16" and 1/8" unless one is typed) and, for rectangular tube, each drilled-face choice: every face, wide faces only, narrow faces only.
  - #10 clearance holes (0.196") on a 0.5" grid: rows are the grid points at least 0.5" in from a face's edges (1" face → 1 row, 2" face → 3), stations are 0.5" apart, centred, at least 0.25" from the ends.
  - Built as an extruded rectangle pair along +Z, then one both-ways through-all cut per reference plane (Top drills the W faces, Right the H faces), sketched through ModelToSketchTransform.
  - 6061 on every configuration, read back to check ("6061 Alloy", then "6061-T6 (SS)").
  - Saved once per size in `_btr-hardware` and inserted at the origin, unmated.
- **Tools in the A popup** (QuickInsert.BuildTools), listed under the selection's lines and found by name when typing:
  - Box tube and Screw by size type a start into the box.
  - Lighten, Auto-assemble, Bolt holes and Gears/belt/chain are greyed, saying what to select, until the selection fits.
- **A works in parts too** (Hotkeys): tools only, for Lighten. Shift+A stays assembly-only.
- **Lighten from an assembly** (LightenSw.RunOnComponent): selects the component, then `IAssemblyDoc.OpenCompFile`. It finds the same face in the part by area plus plane (in part or assembly space), selects it and runs Lighten.

## Tubes from sketch lines and Plate from sketch (added 2026-12-16, verified in SOLIDWORKS on scratchpad Frame Test)

**Tubes along layout lines** (TubeFrame.cs): select lines of a layout part's sketch, or of a sketch in the assembly (not in sketch edit), then A → "Box tube along N sketch lines".
- **Card:** size, wall, holes, and Flat (wide faces on the sketch plane) or Standing.
- **Reading a line:** ends via ISketch.ModelToSketchTransform.Inverse, then comp.Transform2 for a component's sketch.
- **Sketch plane:** the sketch feature's RefPlane parent; in assembly context `comp.FeatureByName(name)`. A sketch on a face has no plane, so its tube can turn about its line.
- **Mates (by selection):** planes and sketch entities aren't IEntity, so Mater's helpers can't take them.
  - Tube Top (Flat) or Right (Standing) plane coincident with the sketch plane, the other plane coincident with the line.
  - Front plane coincident with the start point, or a distance mate when the end is trimmed. The distance mate is checked after a rebuild and flipped if wrong.
- **Corners** (FindJoints, Cuts): L = shared ends (the longer tube runs through), T = an end partway along another line.
  - The butting tube stops a·(1+|cos φ|)/sin φ from the joint (a = in-plane half-width).
  - At an L the through tube is extended to cover the butting tube's end.
  - Verified 2026-12-16: 24/12/10" lines → 25/11/7" tubes.
- **Records for the out-of-date check** (TubeCheck, below): an assembly custom property per tube, `BTR Tube <component>` = `v1|group|line|start|end|startEnd|endEnd`. The line itself is found through the tube's mate.
  - Tube parts also carry `BTR Tube` = `WxHxwall|length|holes`.

**Plate from sketch** (PlateSketch.cs): an assembly sketch can't be extruded, so this makes a real part. Click one line of a closed outline, then A → "Plate from this sketch".
- **Outlines:** lines, arcs and circles are chained into closed loops (points matched to 0.01 mm, exactly two segments per point). Nesting is by area plus point-in-polygon: even depth = plate outline, its direct children = holes. Splines are skipped with a note.
- **The part:** saved as `<assembly folder>\Plates\<asm> - <sketch> plate.SLDPRT` (never overwritten), 6061, with a `BTR Plate` property. Its origin is on the outline's lowest-left corner.
- **Fully defined:** that corner is made coincident with Point1@Origin, then `SketchManager.FullyDefineSketch` runs (baseline dimensions; horizontal, vertical, coincident and equal relations). Without the origin tie it added 17 dimensions and stayed under-defined.
- **Placement:** exactly on the sketch. Fixed for an assembly sketch, lock-mated (swMateLOCK) to the component for a sketch inside a part.
- **A plate's own sketch is skipped.** It lies exactly on the assembly sketch, and picking it locked a new plate to the old one.

## Sketch patterns and motor flip (added 2026-12-16, verified in SOLIDWORKS)

**Sketch patterns** (SketchPatterns.cs): while editing a 2D sketch, Shift+A (plain A stays SOLIDWORKS' line/arc toggle) or ⋯ › Sketch pattern….
- **Motor bolt pattern:** Kraken X60 / X44, NEO, NEO Vortex, Falcon 500 (MotorFace table; vendor docs 2026-12-16: X60 2" and X44 1.375" circles, 30° hole grid, 3/4" pilot; Vortex pilot unconfirmed). Pilot hole = pilot + 0.010", #10 holes at 0.196".
- **Two axles:** gear pair 20DP (C = (N1+N2)/40 + 0–0.0037" extra), belt (HTD5/GT2) or chain (#25/#35). Each axle gets a point, a bearing bore or a motor pattern.
- **Belts and chains go by the wanted C-C:** the stock belt (5-tooth steps) or whole-link chain whose exact C is nearest, and that clears and wraps as Belts/Chains.Options require, is drawn at its exact C. That is dead centre of Shift+A's fit window (−0.005"/+0.020"), so the auto-assembler offers that drive.
- **Constraints:** the pattern holds its shape but floats as a whole. Hole spacing = radial construction lines + angle dimensions between them (collinear at 180°), sizes and the C-C dimensioned. Nothing ties it to the origin or to horizontal, so the user drags, spins and dimensions it to their plate. Hole-on-circle relations alone came apart when dragged; tying it to the origin and horizontal left nothing to place.
- Drawn with AddToDB, swInputDimValOnCreate off (restored after), relations by selection + SketchAddConstraints.

**Auto-assembler motor flip** (AutoAssembler.Plan):
- **The same motor pattern on two plates on one axis is ONE motor** plus wrench access for its screws: those holes are left empty, with a note. Before this, a duplicated gearbox plate planned two Krakens on one axis and every drive option "hit" the other motor.
- **Double-click a motor on the plan card to flip it:** to the last plate along the axis (when the pattern is on several), else to the other face of its plate. The card closes with Retry and Run plans again, so the drives follow. Flips are kept for the session by MotorKey (assembly path + the axis line, rounded to 0.5 mm).

## Drive build fixes (2026-12-17 to 12-20, verified in SOLIDWORKS on the Kraken belt/gear test gearbox)

- **Pulley groove** (Belts.Groove): the narrowest facing-in flange pair with a gap from belt width −0.1 mm to +8 mm.
  WCP-1178 16T GT2 SplineXS has a 15 mm groove (WCP-0663 36T: 10.7 mm), so the old +4 mm limit found none and the
  pulley and belt landed outside the plate.
- **Belt/chain loops are centred on the plate holes, never on a turning wheel** (Belts.Hub: the motor hole, then the
  shaft's bearing hole, then Geo.MainAxis). A concentric mate from the rigid loop to the 36T pulley's flange locked
  the pulley, its hex shaft and its bearings: nothing on that shaft would turn.
- **Hex shaft length includes the bearing flanges:** each placed bearing's outermost flat is measured at build time,
  and the shaft end is mated to bearing A's outer flat. Without the flanges it was a little short at both ends.
- **One last ForceRebuild3** after Inserter.Finish. Straight after the build, SOLIDWORKS reported the shaft and its
  bearings fully constrained until something rebuilt the assembly.
- **Wheels are linked by gear mates** (LinkWheels, Mater.Gear = AddMate5 swMateGEAR on the two main-axis rounds),
  1:ratio, reversed for belts and chains. Turning one wheel turns the other.
- **Gear teeth are phased before the gear mate** (PhaseGears). WCP gears have one cylinder tip face per tooth at
  the largest radius, so tooth directions come from those faces' Mid.
  - Meshed = with one gear's tooth pointing at the other gear, the other has a gap there; the other gear turns by
    −α·N1/N2.
  - A motor pinion turns alone (concentric only). On two shafts, the shaft group turns: everything built this run
    whose main axis is on that line, except motors, belts and chains. That rotation is rigid, so no mate breaks.
  - A shaft already linked by a gear mate is left alone. The rotation is Transform2 × CreateTransformRotateAxis, and
    the result is checked (a wrong-sign turn is undone).
- **Screws into the motor** (PlanMotorScrews, after a rebuild once the motor has moved):
  - The Kraken STEP's #10-32 holes are 0.159" cylinders that are NOT Concave in Geo. They are found by size (R 1.5–3.5 mm)
    on the motor's bolt circle and marked Concave, so Bolting.PlanStack and Fasteners.IsTapFor accept them.
  - Motors.BestBolt turns the motor to the hole position that lines up the most plate ring holes. The X60's 12-position
    grid has an empty spot, and the 4th screw landed on it.
- **Partial cylinders aren't holes** (Geo.WholeHoles, Round.Sweep from GetUVBounds). Lighten pocket fillets were read as
  holes: 8 motors and 180 #4-40 screws. A face counts as a hole only if it goes ≥ 2π−0.1 round, alone or with its
  same-axis, same-radius neighbours on that component. On the test plates: 232 round faces → 6 holes.
- **Library parts open writable** (Inserter.AddFile + MakeWritable). Opened read-only, mating marked them changed and
  every assembly save asked for Save As on each. A file read-only on disk still opens read-only.

## Out-of-date check for tubes (added 2026-12-28, verified in SOLIDWORKS on an assembly sketch)

Edit a layout line → the pane footer shows "1 tube out of date. Update" and the A popup's first line is "Update 1
out-of-date tube". Nothing changes until the user picks Update. Not yet tried on a sketch inside a layout part.
- **TubeWatch:** ActiveModelDocChangeNotify and the assembly's RegenPostNotify2 only restart a 0.9 s timer. The check
  runs from the timer on the UI thread, never inside the event, and waits while a sketch is open or the pane is busy
  (`TubeWatch.Busy`, counted in LibraryPane.Run).
- **TubeCheck.Check** is read-only. It finds each tube's line and start point through its mates, rebuilds the joints from
  the records, reruns TubeFrame.Cuts, and compares length and start (0.0015"). Flat/Standing comes from the tube's
  Y axis against the sketch normal. Lightweight and suppressed tubes are skipped; a tube with no line is "line gone".
- **TubeCheck.Update** (one undo): delete the end mate, ReplaceComponents2 with re-attach (the sketch-plane and line
  mates carry over), redo the end mate (TubeFrame.MateEnd), rewrite the records. The replaced component is a new object
  with a new name, so it is found by path and position, and all old record keys are deleted before new ones are added.
- **A mate to a sketch in the assembly itself reports the ROOT component as its owner** (`IsRoot()`, Transform2 null),
  not null as a selection does. Reading its transform threw on every check, so the banner never showed (2026-12-28).

## BTR Lighten (added 2026-12-15, verified in SOLIDWORKS on a Test Gearbox plate)

⋯ › "Lighten selected face…" in a PART (not an assembly): select the plate's flat face first. Lighten.cs follows
btr-lighten's pockets.js step for step, on Clipper2 (NuGet, `Clipper2Lib.dll` shipped next to the DLL and in the
installer) instead of GEOS. Units: mm in the face's 2D frame (x = longest straight outline edge, origin = outline box
centre). Edges are sampled with ICurve.Evaluate2 over the edge's own UMin..UMax (reversed if !Sense), not GetTessPts.
Pocket outlines go through FitArcs (rounded corners back to 3-point arcs), are sketched on the face (AddToDB) via
sketch.ModelToSketchTransform, then FeatureCut4 through all (retried flipped), named "BTR Lighten", one undo step.
Offline check (scratchpad LightenProbe, the web app's demo plate): isogrid 36 pockets 57% removed in ~150 ms; all six
patterns render right. Settings remembered in HKCU `Lighten`. Not done yet: custom ribs, X/Y pattern shift.

## Ideas queued

Next for the FRCShaper tools: toothed belts, split 15 mm pulleys, gears from a layout sketch, motor planetaries, config pills in the A popup.

FRC generators (hex shaft; box tube and belt/chain C-C in a sketch done 2026-12-16), favorites/recents,
more vendors (REV, Thrifty Bot, Swyft, AndyMark, hardware).

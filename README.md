# BTR Library for SOLIDWORKS 2026

Part of the Butler Tech Robotics app set (BTR Blockout, BTR Calc, BTR Lighten). Repo name: `btr-library`.

A SOLIDWORKS add-in that works like FRCDesignLib / FRCDesignApp in Onshape. It puts a
searchable library of FRC COTS parts in the Task Pane and lets you insert them with one click.

## What it does

- **BTR Library tab in the Task Pane**, with a Vendor › Category › Part tree.
- **Instant search** across names, vendors, categories and tags. You can search for things like `kraken`, `24T`, `2x1` or `hex bearing`.
- **3D preview** of each part. Drag to rotate, right-drag to pan, scroll to zoom, double-click to reset. Parts without a preview yet show their thumbnail (or a `.png` you put next to the part) and a **Load 3D** button.
- **Configuration picker**, so one file can hold every size (for example a gear file with 12T–60T configurations).
- **Select a hole, then Insert, and it goes in mated** (like FRCShaper in Onshape). Click a hole's round face or its
  edge in the assembly, pick a bolt, bearing or other part in the pane, and press **Insert** or **Enter**. The part is
  mated concentric to the hole, and its head or flange is mated onto the face you clicked next to. Select several holes
  (Ctrl+click) to get one mated copy in each. Select a round shaft instead and the part goes on it, mated concentric
  only so you can still slide it. One **Ctrl+Z** undoes the whole insert.
- **Hex parts.** Click one flat of a hex shaft, then insert a gear, pulley, sprocket or hex bearing: two flats of its hex
  bore go against two flats of the shaft, so it's centred and turned to match, and it can still slide along the shaft.
- **Part search (A key).** In an assembly, press **A** with the mouse over the graphics area. A search box opens at
  the cursor. Type the part the way you'd say it (`20t gear`, `1/2 hex bearing`, `kraken`, `10-32 x 1.5`; 1/2, .5
  and 0.500 all match), pick a line with ↑ ↓ and press **Enter**. Anything selected (holes, a shaft, a hex flat) gets
  the part mated on it.
- **Bolts, nuts and spacers.** Select the hole where the screw head goes, then the far hole or face, and press **A**.
  The top line is the screw that fits: the hole sets the size (#4-40, #8-32, #10-32, 1/4-20), the stack sets the
  length (the stock length that reaches through a Nylock nut), and a gap between the parts gets a spacer cut to fit.
  Ctrl+click several head holes first to do a whole row with one Enter.
- **Motors.** Select a motor mount's middle hole, then one bolt hole of its circle, and press **A**. The distance
  says which motors fit (2" circle: Kraken X60, Falcon, NEO, Vortex; 1.375": Kraken X44). Pick one and it goes on
  that face, centred, with its bolt holes lined up with yours.
- **Gears.** Click a flat on each of two hex shafts and press **A**: the lines at the top are every 20DP gear pair
  in the library that meshes at that distance (20DP: the two tooth counts add up to 40 × the distance in inches;
  WCP's small pinions cut for a bigger gear's spacing are counted right). Pick one and both go on, mated to their
  shafts and held in one plane. They can still slide along the shafts together, and you turn them by hand so the
  teeth mesh.
- **Pulleys and belts.** The same two-shaft selection also lists every HTD5 or GT2 pulley pair in the library with a
  stock belt (5-tooth steps) that fits the distance: up to 0.020" tight or 0.005" loose. Pick one and the pulleys go on
  in one plane, and a belt is made for you at the real distance and mated round them. Each line names the stock belt
  to buy, like "60T HTD5 9mm". The belt is a plain band with no teeth.
- **Auto-assemble (Shift+A).** In an assembly of plates, press **Shift+A**. BTR reads the plates' holes and plans
  motors on motor mounts, flanged bearings in 1.125"/1"/0.875" holes, a 1/2" hex shaft between bearing holes that
  line up, gears or pulleys and a belt between any two shafts (or a motor and a shaft) that sit the right distance
  apart (where both fit, gears start ticked), and screws, nuts
  and spacers between bolt holes that line up. Each gear line lists the pairs that fit; the smallest gear on the motor
  side is ticked to start, and you can tick another. The plan card lists it all; untick what you
  don't want and press **Enter** to build. Everything is mated, and one **Ctrl+Z** undoes it.
- Screws, nuts, spacers, hex shafts and belts are made for you the first time they're needed (in `_btr-hardware` in the
  library folder), so nothing needs Toolbox. The shortcuts can be turned off in **⋯**, which also has
  **Part search…** and **Auto-assemble…**.
- **Insert** with nothing selected puts the part at the origin, selected, so you can drag or mate it.
  - **Drag** a part from the tree into the graphics area to place it interactively. Dragging always uses the default configuration.
  - **Double-click** a part, or select it and press **Enter**, to insert it.
- **Insert into a part** gives you a derived body (Insert › Part), like deriving a part in Onshape.
- **STEP support**: vendor STEP files are converted to SOLIDWORKS files the first time you use them, then cached.
- **Open**, **Show file** and **Vendor page** buttons.

## Claude bridge (use SOLIDWORKS from Claude Code)

The add-in can run a small MCP server on your own PC, so Claude Code can read and work in SOLIDWORKS. It's the
SOLIDWORKS side of a Cortex-style workflow. It's **off** until you turn it on, it only listens on `127.0.0.1`, and it
needs a token.

1. In the BTR pane: **⋯ › Claude bridge › On**.
2. **⋯ › Claude bridge › Copy Claude Code setup command**, paste it into a terminal and run it once. It looks like
   `claude mcp add --scope user --transport http btr-solidworks http://127.0.0.1:47115/mcp --header "Authorization: Bearer …"`.
3. Restart Claude Code. `/mcp` should list **btr-solidworks**.

Tools: `solidworks_status`, `list_components`, `get_selection` (measures selected holes, shafts and hex flats),
`search_library`, `insert_part` (mates onto your selection, like the Insert button), `gear_pairs`, `belt_options`,
`new_document`, and `run_csharp`. `run_csharp` lets Claude run C# against the SOLIDWORKS API for anything the other
tools don't do. It stays off unless you tick **⋯ › Claude bridge › Allow Claude to run code**. The pane's status line
shows each command as it runs. **New access token** cuts off old setups. **Show bridge log** opens
`%LOCALAPPDATA%\BtrLibrary\bridge.log`.

For a whole Cortex-style workflow (kickoff → brief → rough concept with poses and numbers → compare → detail), install
the **BTR Cortex** Claude Code plugin from this repo: see [plugin/README.md](plugin/README.md).

## Look and feel

The task pane uses the same theme as the other BTR apps:
- The charcoal brand bar with the BTR logo, plus the 325-blue and 144-orange stripes.
- Barlow / Barlow Condensed type, which is embedded so it looks the same on every PC.
- Orange primary buttons, rounded cards, and the orange-square section labels.

Like the web apps, it follows the Windows light/dark setting automatically. To force Light or Dark, click **⋯ › Theme**.

## Install (students)

1. Go to [Releases](https://github.com/ButlerTechRobotics/btr-library/releases/latest) and download
   **BTR-Library-Setup-&lt;version&gt;.exe**.
2. Close SOLIDWORKS, run the installer, and approve the admin prompt.
3. Start SOLIDWORKS and open the **BTR** tab in the Task Pane on the right.
   If it isn't there, turn on **BTR Library** under **Tools › Add-Ins**.

When a new version comes out, the pane shows an orange **Update available** link: download it and run it the same way.
To remove the add-in, uninstall **BTR Library for SOLIDWORKS** from Windows Settings › Apps.

## Building and releasing (maintainers)

You need a PC with SOLIDWORKS 2026 (the build uses its API files), the .NET SDK and [Inno Setup 6](https://jrsoftware.org/isdl.php).
Visual Studio is optional.

- **Release:** bump `<Version>` in `src/BtrLibrary.csproj`, commit and push, then run
  `.\scripts\release.ps1 -Publish`. It builds the add-in and the installer, and attaches the installer to a new GitHub release.
  Without `-Publish` it only builds `dist\BTR-Library-Setup-<version>.exe`.
- **Parts:** don't need a release. Edit `manifest/library.json` and push (see Sync below).
- **Developing:** build with `dotnet build src\BtrLibrary.csproj -c Release` (close SOLIDWORKS first, it locks the DLL)
  and register the build folder once with `scripts\install.bat` (run as administrator). If SOLIDWORKS isn't in
  `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS`, change `SwApiDir` in the `.csproj`.
  Installing a release afterwards re-points SOLIDWORKS at the installed copy, and the other way around.

## Parts come pre-loaded (Sync)

Teammates don't download CAD by hand. The team **parts list** is
[`manifest/library.json`](manifest/library.json) in this repo. When SOLIDWORKS starts, or when you click **Sync**, the add-in reads it from GitHub and
downloads every listed part it doesn't already have, straight from the vendor, into
`Documents\BTR Library` (or whatever library folder you've picked). Files that already exist are skipped, so syncing again is fast.

- **Currently included:** 355 parts (about 800 MB of STEP files). Motors and electronics: Kraken X60/X44, NEO Vortex with SPARK Flex, REV PDH, CTRE PDP 2.0, Limelight 4/3G/3. WCP power transmission: 236 gears (aluminum and steel; 1/2" hex, 3/8" hex, SplineXL, SplineXS and motor bores), 38 HTD5/GT2 pulleys, 50 #25/#35 sprockets, 7 flanged bearings and 14 chain parts.
- **Adding parts = a commit.** Add entries to `manifest/library.json` and push to `main`. Everyone picks them up on their
  next Sync without reinstalling (GitHub's raw file cache can take a few minutes). Shared 3D previews work the same way via `manifest/previews/`.
- **Offline**, Sync falls back to the copy of `library.json` that was built into the add-in.
- Use **⋯** to turn auto-sync off, or **⋯ › Set parts list URL…** to point at a different list (empty = this repo's list).
- If the library is on a shared team drive, only one person has to sync.

Each entry in `library.json` looks like this:

```json
{ "vendor": "WCP", "category": "Gears/20DP Steel Hex Bore",
  "name": "24T Steel Gear 20DP (WCP-0736)", "sku": "WCP-0736",
  "url": "https://wcproducts.info/files/frc/cad/WCP-0736.step",
  "productUrl": "https://wcproducts.com/products/steel-hex-bore-gears",
  "description": "24t steel spur gear, 20 DP, 1/2\" hex bore, 4140 steel",
  "tags": ["gear", "20dp", "24t", "hex"] }
```

`url` can point at a `.step`, `.sldprt` or `.zip` file. Zip files are unpacked into a folder.

### Sharing 3D previews

Building a 3D preview means SOLIDWORKS has to open (and for STEP, convert) the part, which is slow. Do it once for the whole team:

1. On one PC, Sync, then click **⋯ › Build 3D previews**.
2. Click **⋯ › Export previews for sharing…** and pick the `previews` folder next to `library.json`
   (`manifest\previews` in this repo). Commit it.
3. Everyone else gets the previews on their next Sync, so every part opens in 3D right away.

Previews are named after the part file's contents, so they match on any PC, and a preview goes stale on its own when a vendor updates the CAD.
Sync looks for them at `previews/` next to the parts list URL. For the built-in list, it uses the `previews` folder shipped next to the DLL.
To keep them somewhere else, add `"previews": "<url>"` to `library.json`.

## Adding your own parts by hand

```powershell
powershell -ExecutionPolicy Bypass -File scripts\New-FrcLibrary.ps1 -Root "D:\BTR Library"
```

This step is optional. It builds the folder tree (WCP, REV, CTRE, AndyMark, Thrifty Bot, Swyft, Hardware, Team Parts…).
Download CAD from the vendors' sites and drop it into the matching folders. Then click the
**Library:** path at the bottom of the task pane and pick the folder.

```
BTR Library\
  WCP\Gears\20DP Spur Gear.SLDPRT        <- configurations: 12T, 14T, ... 60T
  WCP\Gears\20DP Spur Gear.meta          <- optional: description, tags, url
  CTRE\Motors\Kraken X60.STEP            <- converted on first insert
  REV\Structure\MAXTube 1x2.SLDPRT
```

**For teams:** put the library on a shared drive that has the **same drive path on every
computer**. SOLIDWORKS assemblies store absolute paths to their components. Library files open
read-only when inserted, so nobody edits the shared copy by accident.

## Project layout

| File | What it does |
|---|---|
| `SwAddin.cs` | SOLIDWORKS entry point, COM registration and task pane setup |
| `LibraryPane.cs` | Task pane UI: search, tree, preview, buttons, drag-and-drop |
| `LibraryIndex.cs` | Scans the library folder and reads `.meta` files |
| `Inserter.cs` | SOLIDWORKS API calls: insert into an assembly or part, convert STEP, configurations |
| `Support.cs` | Settings (registry), thumbnails, natural sort, generated tab icons |

## Ideas for v2

- FRC generators like the popular FeatureScripts: box tube with a 0.5" hole pattern, hex shaft, belt/chain center-to-center calculator.
- A favorites and recently-used list.
- A shared vendor-library download so teams don't each have to build their own.

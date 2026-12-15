---
name: setup
description: One-time setup for BTR Cortex in a robot folder. Checks the SOLIDWORKS bridge connection, the BTR parts library and templates, and creates btr-cortex.json. Use when the user starts using BTR Cortex, or when another btr-cortex skill can't find btr-cortex.json or the btr-solidworks tools.
argument-hint: "[team number]"
---

# BTR Cortex setup

Get this folder and this PC ready for the other skills. Fix what you can, and give the user exact steps for the rest.
End with a readiness list.

Read `${CLAUDE_PLUGIN_ROOT}/reference/work-folder.md` first.

## 1. The work folder

- If `btr-cortex.json` exists, read it and say what's in it.
- If not, create it in the current folder. Team: `$ARGUMENTS` if it's a number, otherwise ask (144 or 325 for Butler
  Tech). `game`: leave `""` (kickoff fills it). `cad_folder`: ask where the team keeps SOLIDWORKS files; default `"CAD"`.
- If this is a git repo, suggest committing `btr-cortex.json` and the `games/` folder. SOLIDWORKS files are big
  binaries; follow whatever the team already does for `cad_folder` (often a shared drive, not git).

## 2. The SOLIDWORKS bridge

Call `solidworks_status` (MCP server `btr-solidworks`).

- **Tool not available:** the bridge isn't set up. Tell the user:
  1. Install the BTR Library add-in (github.com/ButlerTechRobotics/btr-library/releases) if the BTR tab isn't in the
     SOLIDWORKS Task Pane.
  2. In the BTR pane: **⋯ › Claude bridge › On**.
  3. **⋯ › Claude bridge › Copy Claude Code setup command**, paste it in a terminal, run it. If the terminal says
     `claude` isn't recognised (the Claude desktop app only, no CLI), add the server to `~/.claude.json` under
     `"mcpServers"` instead: `"btr-solidworks": {"type": "http", "url": "http://127.0.0.1:47115/mcp",
     "headers": {"Authorization": "Bearer <token from the copied command>"}}`.
  4. Restart Claude Code and run `/btr-cortex:setup` again.
- **Tool fails with a connection error:** SOLIDWORKS isn't running, or the bridge is off in the pane.
- **401:** the token changed. Run `claude mcp remove btr-solidworks`, then copy the setup command again.

From the status, check and report:
- The library has parts. If it says 0, the user should click **Sync** in the BTR pane.
- `run_csharp` is allowed. The concept skill needs it to draw blocks. If it's off, explain that it lets Claude run
  code inside SOLIDWORKS and that they can turn it on under **⋯ › Claude bridge › Allow Claude to run code** while
  they work with Claude. Don't push. Everything except concept geometry works without it.

## 3. Templates

Call `new_document` only if the user agrees (it opens a new window). A failure saying there's no default template
means: **Tools › Options › System Options › Default Templates**, set Part and Assembly. Otherwise skip this and
let concept find out.

## Report

A short list, each line ✓ or ✗ with the fix: work folder, bridge, library, run_csharp, team number, CAD folder.

Next: `/btr-cortex:kickoff <game>` to read the game, or `/btr-cortex:brief` if `games/<game>/game.md` already exists.

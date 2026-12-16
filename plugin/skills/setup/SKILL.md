---
name: setup
description: One-time setup for BTR Cortex in a robot folder. Creates btr-cortex.json, checks Python for the Blockout concept checker, and (for detail work) the SOLIDWORKS bridge, the BTR parts library and templates. Use when the user starts using BTR Cortex, or when another btr-cortex skill can't find btr-cortex.json or the btr-solidworks tools.
argument-hint: "[team number]"
---

# BTR Cortex setup

Get this folder and this PC ready for the other skills. Fix what you can, and give the user exact steps for the rest.
End with a readiness list.

Read `${CLAUDE_PLUGIN_ROOT}/reference/work-folder.md` first.

## 1. The work folder

- If `btr-cortex.json` exists, read it and say what's in it.
- If not, create it in the current folder. Team: `$ARGUMENTS` if it's a number, otherwise ask (144 or 325 for Butler
  Tech). `game`: leave `""` (kickoff fills it). `cad_folder`: where the team keeps SOLIDWORKS files (used from detail on); default `"CAD"`, don't hold
  setup up on it.
- If this is a git repo, suggest committing `btr-cortex.json` and the `games/` folder. SOLIDWORKS files are big
  binaries; follow whatever the team already does for `cad_folder` (often a shared drive, not git).

## 2. Concepts: Python

Kickoff, brief, concept and compare need no CAD: concepts are BTR Blockout layouts
(https://butlertechrobotics.github.io/btr-blockout/), measured by `${CLAUDE_PLUGIN_ROOT}/scripts/blockout_check.py`.
Run `python --version` (or `py --version`); it needs Python 3.8+, standard library only. If neither works, tell the
user to install Python from python.org or the Microsoft Store.

## 3. The SOLIDWORKS bridge (only for detail and checklist)

Skip this section if the team is only at the concept stage, and say so in the report.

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
- `run_csharp` is allowed. Detail uses it for anything the other tools can't do. If it's off, explain that it lets
  Claude run code inside SOLIDWORKS and that they can turn it on under **⋯ › Claude bridge › Allow Claude to run
  code** while they work with Claude. Don't push. Detail works without it, with more steps left to the student.

## 4. Templates

Call `new_document` only if the user agrees (it opens a new window). A failure saying there's no default template
means: **Tools › Options › System Options › Default Templates**, set Part and Assembly. Otherwise skip this and
let detail find out.

## Report

A short list, each line ✓ or ✗ with the fix: work folder, team number, Python, then (if checked) bridge, library,
run_csharp, CAD folder.

Next: `/btr-cortex:kickoff <game>` to read the game, or `/btr-cortex:brief` if `games/<game>/game.md` already exists.

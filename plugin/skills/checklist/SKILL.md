---
name: checklist
description: Run the BTR mechanism checklist once on a finished mechanism in SOLIDWORKS (bearings, retention, gear and belt fits, range of motion, hardware lengths, robot limits) and record what's done, open, or needs a person. Use when a student says a mechanism is finished or ready for review.
argument-hint: "<mechanism>"
---

# Mechanism checklist

Argument: `$ARGUMENTS` = the mechanism. Its assembly should be open in SOLIDWORKS.

Read `${CLAUDE_PLUGIN_ROOT}/reference/checklist.md`, `games/<game>/mechanisms/<mech>.md`, the picked concept's file
and `game.md` (for limits).

## Check

Go through every item once. Use the bridge to check what you can:
- `solidworks_status` (is the right assembly active?), `list_components` (bearings, shafts, collars, hardware, part names).
- Ask the student to select things and use `get_selection` for diameters and centre distances.
- `gear_pairs` and `belt_options` at the measured centre distances.
- `run_csharp` (if allowed) with the measure pattern from `${CLAUDE_PLUGIN_ROOT}/reference/solidworks-patterns.md`
  for stowed size, or with interference detection if you know the API for it.

Don't guess. If you can't check an item from the CAD, mark it **needs a person** and say who (a mentor, the
student, the build lead) and what they should look at.

Read-only: don't change the CAD.

## Record

Append a dated **Checklist** section to `games/<game>/mechanisms/<mech>.md`: every item as **done** (how checked),
**open** (what's missing), or **needs a person**. Then tell the student the open items, most important first.

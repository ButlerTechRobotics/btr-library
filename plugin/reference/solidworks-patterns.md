# SOLIDWORKS patterns for run_csharp

Concept geometry is built with the bridge's `run_csharp` tool until the bridge gets dedicated geometry tools. Each
pattern below is one complete `code` value: change the lines marked "edit", leave the rest.

**Status: all four ran in SOLIDWORKS 2026 SP5.2 on 2026-12-15** (save, two blocks, a 35° pose, measure). If one
fails, fix it, say what you changed, and suggest updating this file.

Rules for every snippet:
- C# 5 only: no `$"..."`, no `=>` members, no `?.` on value types, no `out var` / `out object x` in a call and no
  `is T x` patterns (declare the variable first). Write `"a" + b`.
- Units are **metres** (`IN = 0.0254`). Angles are radians.
- Never close or switch away from the user's active document for good. Closing a window you opened makes
  SOLIDWORKS activate whatever window was behind it, which may be a different assembly: activate the assembly again
  AFTER closing too (snippet 2 does). Close documents by full path (`GetPathName()`), never by title.
- **Never sketch in a hidden document** (`DocumentVisible(false)` + `NewDocument`): it crashed SOLIDWORKS 2026.
  New parts are made in a normal window (it flashes up), with `SketchManager.DisplayWhenAdded = false` while drawing.
  Opening existing files hidden is fine.
- Wrap changes to the user's assembly in `StartRecordingUndoObject` / `FinishRecordingUndoObject2` so one Ctrl+Z undoes them.

## Robot coordinates (concept assemblies)

Assembly origin = centre of the frame at floor level. **+X = robot forward, +Y = up, +Z = robot's left.**
Arms pivot about an axis parallel to Z. Block parts are drawn on their Front plane: width along X, height along Y,
depth along Z, centred on their own origin.

## 1. Save the new concept assembly

Run after `new_document` with type `assembly`.

```csharp
string path = @"C:\robot\CAD\2027\concepts\tall-arm\tall-arm.SLDASM";   // edit
System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
int e = 0, w = 0;
bool ok = doc.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
    (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref e, ref w);
log.AppendLine(ok ? "Saved " + path : "Save failed, error " + e);
```

## 2. Add a block

Makes a box part (or reuses the file if it exists) and puts its centre at (x, y, z) in the open assembly.
A new part's window flashes up while it's built.

```csharp
// edit: file, size and place in inches, colour 0..1
string path = @"C:\robot\CAD\2027\concepts\tall-arm\Elevator Stage 1.SLDPRT";
double w = 2, h = 40, d = 1;        // along X, Y, Z
double x = 6, y = 22, z = 0;        // centre, in the assembly
double[] rgb = { 0.95, 0.42, 0.11 };

const double IN = 0.0254;
var asm = doc as IAssemblyDoc;
if (asm == null) { log.AppendLine("Open the concept assembly first."); return null; }
string asmTitle = doc.GetTitle();
IModelDoc2 part = null;
bool made = false;

int oe = 0, ow = 0;
bool wasOpen = false;
if (System.IO.File.Exists(path))
{
    part = (IModelDoc2)app.GetOpenDocumentByName(path);   // OpenDoc6 on a file that's already open throws
    wasOpen = part != null;
    if (part == null)
    {
        // Opening an existing file hidden is fine.
        app.DocumentVisible(false, (int)swDocumentTypes_e.swDocPART);
        try
        {
            part = (IModelDoc2)app.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART,
                (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref oe, ref ow);
        }
        finally { app.DocumentVisible(true, (int)swDocumentTypes_e.swDocPART); }
    }
}
else
{
    // A NEW part must be visible: sketching in a hidden document crashed SOLIDWORKS 2026.
    part = (IModelDoc2)app.NewDocument(app.GetUserPreferenceStringValue(
        (int)swUserPreferenceStringValue_e.swDefaultTemplatePart), 0, 0, 0);
    made = true;
}
if (part == null) { log.AppendLine("Couldn't open or make the part (is a default part template set?)."); return null; }

try
{
    if (made)
    {
        IFeature front = null;
        for (var f = (IFeature)part.FirstFeature(); f != null; f = (IFeature)f.GetNextFeature())
            if (f.GetTypeName2() == "RefPlane") { front = f; break; }
        part.ClearSelection2(true);
        front.Select2(false, 0);
        part.SketchManager.InsertSketch(true);
        part.SketchManager.AddToDB = true;
        part.SketchManager.DisplayWhenAdded = false;
        part.SketchManager.CreateCenterRectangle(0, 0, 0, w * IN / 2, h * IN / 2, 0);
        part.SketchManager.AddToDB = false;
        var feat = part.FeatureManager.FeatureExtrusion2(true, false, false,
            (int)swEndConditions_e.swEndCondMidPlane, 0, d * IN, 0,
            false, false, false, false, 0, 0, false, false, false, false,
            true, true, true, (int)swStartConditions_e.swStartSketchPlane, 0, false);
        if (feat == null) throw new Exception("The extrude failed.");
        part.ForceRebuild3(false);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
        int se = 0, sw = 0;
        if (!part.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref se, ref sw))
            throw new Exception("Save failed, error " + se);
    }

    int ae = 0;
    app.ActivateDoc3(asmTitle, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref ae);
    doc.Extension.StartRecordingUndoObject();
    var comp = asm.AddComponent5(path,
        (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig,
        "", false, "", x * IN, y * IN, z * IN);
    if (comp == null) throw new Exception("AddComponent5 failed.");
    try
    {
        comp.SetMaterialPropertyValues2(new double[] { rgb[0], rgb[1], rgb[2], 1, 1, 0.5, 0.3, 0, 0 },
            (int)swInConfigurationOpts_e.swAllConfiguration, null);
    }
    catch { log.AppendLine("(colour not set)"); }
    doc.Extension.FinishRecordingUndoObject2("Concept block", false);
    log.AppendLine("Added " + comp.Name2 + " at (" + x + ", " + y + ", " + z + ") in");
}
finally
{
    int ae2 = 0;
    app.ActivateDoc3(asmTitle, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref ae2);
    if (!wasOpen) app.CloseDoc(part.GetPathName());
    // Closing the part's window activates the window behind it, which may be another assembly: come back.
    app.ActivateDoc3(asmTitle, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref ae2);
}
doc.EditRebuild3();
doc.GraphicsRedraw2();
return null;
```

Fix the drivetrain block in place after adding it (select it, then `asm.FixComponent()`), and leave moving blocks free.

## 3. Show a pose: swing a block about a pivot

Puts a component at angle `deg` about an axis parallel to Z through the pivot, starting from where it was added
(its "home" centre). 0° = as built; positive = counter-clockwise seen from the robot's left (+Z), so a forward-pointing
arm lifts. Checked 2026-12-15: a 12" arm at 35° put its tip at (9.83, 36.88) in, exactly as calculated.

```csharp
string name = "Arm-1";                       // edit: component name from list_components
double[] home = { 6, 30, 0 };                // edit: centre where it was added, in
double[] pivot = { 0, 30, 0 };               // edit: pivot point, in
double deg = 35;                             // edit

const double IN = 0.0254;
var asm = (IAssemblyDoc)doc;
var comp = (IComponent2)asm.GetComponentByName(name);
if (comp == null) { log.AppendLine("No component " + name); return null; }
double a = deg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
// Rotate the home position about the pivot (in the XY plane).
double ox = home[0] - pivot[0], oy = home[1] - pivot[1];
double tx = (pivot[0] + c * ox - s * oy) * IN, ty = (pivot[1] + s * ox + c * oy) * IN, tz = home[2] * IN;
// SOLIDWORKS transform array: 3x3 rotation (row vectors), translation, scale, 3 unused.
double[] m = { c, s, 0, -s, c, 0, 0, 0, 1, tx, ty, tz, 1, 0, 0, 0 };
var mu = (IMathUtility)app.GetMathUtility();
doc.Extension.StartRecordingUndoObject();
comp.Transform2 = (MathTransform)mu.CreateTransform(m);
doc.Extension.FinishRecordingUndoObject2("Pose " + deg + " deg", false);
doc.EditRebuild3();
doc.GraphicsRedraw2();
log.AppendLine(name + " at " + deg + " deg");
```

For an elevator stage, skip the rotation: `m = { 1,0,0, 0,1,0, 0,0,1, home[0]*IN, (home[1]+lift)*IN, home[2]*IN, 1,0,0,0 }`.

### 3b. An arm riding on an elevator

Lift the carriage, then swing the arm about its pivot raised by the same lift. Tested 2026-12-15 (elevator-arm test
concept): every pose matched the hand numbers to 0.01".

```csharp
double lift = 30, deg = 20;                                       // edit
double[] carriageHome = { -2, 17, 0 };                            // edit: carriage centre where it was added, in
double[] armHome = { 11, 22, 0 }, pivot = { -1, 22, 0 };          // edit: arm centre at 0°, and its pivot, elevator down

const double IN = 0.0254;
var asm = (IAssemblyDoc)doc;
var mu = (IMathUtility)app.GetMathUtility();
var car = (IComponent2)asm.GetComponentByName("Carriage-1");     // edit
var arm = (IComponent2)asm.GetComponentByName("Arm-1");          // edit
doc.Extension.StartRecordingUndoObject();
car.Transform2 = (MathTransform)mu.CreateTransform(new double[] { 1,0,0, 0,1,0, 0,0,1,
    carriageHome[0] * IN, (carriageHome[1] + lift) * IN, carriageHome[2] * IN, 1,0,0,0 });
double a = deg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
double px = pivot[0], py = pivot[1] + lift, ox = armHome[0] - pivot[0], oy = armHome[1] - pivot[1];
arm.Transform2 = (MathTransform)mu.CreateTransform(new double[] { c, s, 0, -s, c, 0, 0, 0, 1,
    (px + c * ox - s * oy) * IN, (py + s * ox + c * oy) * IN, armHome[2] * IN, 1, 0, 0, 0 });
doc.Extension.FinishRecordingUndoObject2("Pose lift " + lift + " arm " + deg, false);
doc.EditRebuild3();
doc.GraphicsRedraw2();
```

## 4. Measure the robot

Reports each component's box and the whole robot's extents, in inches. Use it to check the numbers you worked out
by hand: height above the floor, how far past the frame it reaches.

```csharp
const double IN = 0.0254;
var asm = (IAssemblyDoc)doc;
double[] all = { 1e9, 1e9, 1e9, -1e9, -1e9, -1e9 };
foreach (object o in (object[])asm.GetComponents(true))
{
    var comp = (IComponent2)o;
    if (comp.IsSuppressed()) continue;
    var b = (double[])comp.GetBox(false, false);
    if (b == null) continue;
    for (int i = 0; i < 3; i++) { all[i] = Math.Min(all[i], b[i]); all[i + 3] = Math.Max(all[i + 3], b[i + 3]); }
    log.AppendLine(comp.Name2 + ": X " + (b[0] / IN).ToString("0.0") + ".." + (b[3] / IN).ToString("0.0") +
        "  Y " + (b[1] / IN).ToString("0.0") + ".." + (b[4] / IN).ToString("0.0") +
        "  Z " + (b[2] / IN).ToString("0.0") + ".." + (b[5] / IN).ToString("0.0"));
}
log.AppendLine("Robot: X " + (all[0] / IN).ToString("0.0") + ".." + (all[3] / IN).ToString("0.0") +
    "  height " + (all[4] / IN).ToString("0.0") + "  Z " + (all[2] / IN).ToString("0.0") + ".." + (all[5] / IN).ToString("0.0"));
```

`GetBox` is an axis-aligned box, slightly larger than the part when it's rotated. Good enough for a concept.

The end effector's exact position: a point in the arm block's own coordinates (its tip is half its length along +X
from its centre), moved by the component's transform. Add this to the measure code:

```csharp
var tipArm = (IComponent2)asm.GetComponentByName("Arm-1");       // edit
double halfLength = 12;                                           // edit: half the arm block's length, in
var mu = (IMathUtility)app.GetMathUtility();
var tip = (double[])((IMathPoint)((IMathPoint)mu.CreatePoint(new double[] { halfLength * IN, 0, 0 }))
    .MultiplyTransform(tipArm.Transform2)).ArrayData;
log.AppendLine("Arm tip: (" + (tip[0] / IN).ToString("0.00") + ", " + (tip[1] / IN).ToString("0.00") + ") in");
```

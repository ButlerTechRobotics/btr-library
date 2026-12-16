# SOLIDWORKS patterns for run_csharp

For SOLIDWORKS work through the bridge's `run_csharp` tool (detail, checklist, or a SOLIDWORKS block model when the
team asks for one). Concepts themselves are BTR Blockout layouts now (`blockout-format.md`), not SOLIDWORKS. Each
pattern below is one complete `code` value: change the lines marked "edit", leave the rest.

**Status: all of these ran in SOLIDWORKS 2026 SP5.2 on 2026-12-15** (elevator-arm test concept: blocks, pivot holes, mates, poses by mate values, measure). If one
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

Fix the frame and every structural block (a fixed elevator stage, a tower) after adding them: select each, then
`asm.FixComponent()`. Leave moving blocks free: pattern 3 mates them.

### 2b. A block with a pivot hole

A block that pivots (an arm) or carries a pivot (a carriage, a tower) needs a real hole for a concentric mate. Add
this inside pattern 2's `if (made)` block, right after `part.ForceRebuild3(false);` and before the save. `hx, hy` is
the pivot in the block's own coordinates, inches from its centre (an arm 24" long pivoting at its back end:
`hx = -12, hy = 0`). A hole on an edge comes out as a half-cylinder; that still mates.

```csharp
double hx = -12, hy = 0;                                          // edit
part.ClearSelection2(true);
front.Select2(false, 0);
part.SketchManager.InsertSketch(true);
part.SketchManager.AddToDB = true;
part.SketchManager.CreateCircleByRadius(hx * IN, hy * IN, 0, 0.25 * IN);
part.SketchManager.AddToDB = false;
var pivotCut = part.FeatureManager.FeatureCut4(false, false, false,
    (int)swEndConditions_e.swEndCondThroughAll, (int)swEndConditions_e.swEndCondThroughAll,
    0, 0, false, false, false, false, 0, 0, false, false, false, false, false, true, true, true, true, false,
    (int)swStartConditions_e.swStartSketchPlane, 0, false, false);
if (pivotCut == null) throw new Exception("The pivot hole failed.");
pivotCut.Name = "Pivot";
part.ForceRebuild3(false);
```

## 3. Mate the mechanisms

Concepts get real mates, so the team can drag the arm and the elevator in SOLIDWORKS and every pose stays
consistent. Tested 2026-12-15 on the elevator-arm test concept. Run it once, with the blocks at their home
positions (as added). The helpers find a block's face by its normal in the block's own coordinates, its pivot hole,
or its reference planes (0 = Front, 1 = Top, 2 = Right; Front = the robot's centre plane for every block).

- **Slider** (elevator carriage, stage, telescope): coincident face to face against what it rides on, coincident
  Front planes, and a **limit distance** mate between its Top plane and the frame's Top plane: nominal = the home
  distance, lower = home, upper = home + travel.
- **Hinge** (arm, wrist, intake pivot): concentric pivot holes plus coincident Front planes, then a **limit angle**
  mate between its Top plane and the carrier's Top plane (lower and upper = the angle range).

```csharp
const double IN = 0.0254;
var asm = (IAssemblyDoc)doc;
var frame = (IComponent2)asm.GetComponentByName("Frame-1");                  // edit: names from list_components
var stage = (IComponent2)asm.GetComponentByName("Elevator Stage 1-1");
var car = (IComponent2)asm.GetComponentByName("Carriage-1");
var arm = (IComponent2)asm.GetComponentByName("Arm-1");
double carriageHomeAboveFrame = 14, travel = 30;                            // edit: in (carriage centre minus frame centre)
double armHomeDeg = 0, armMinDeg = 0, armMaxDeg = 90;                       // edit: the arm as built, and its range

Func<IComponent2, double[], object> Face = delegate(IComponent2 c, double[] n)
{   // n = the face's outward normal in the block's coordinates; null = the pivot hole
    var part = (IPartDoc)c.GetModelDoc2();
    foreach (object bo in (object[])part.GetBodies2((int)swBodyType_e.swSolidBody, true))
        foreach (object fo in (object[])((IBody2)bo).GetFaces())
        {
            var f = (IFace2)fo; var s = (ISurface)f.GetSurface();
            if (n == null) { if (s.IsCylinder()) return c.GetCorresponding(f) ?? f; continue; }
            if (!s.IsPlane()) continue;
            var fn = (double[])f.Normal;
            if (Math.Abs(fn[0] - n[0]) + Math.Abs(fn[1] - n[1]) + Math.Abs(fn[2] - n[2]) < 1e-6) return c.GetCorresponding(f) ?? f;
        }
    return null;
};
Func<IComponent2, int, IFeature> Plane = delegate(IComponent2 c, int k)
{
    int i = 0;
    for (var f = (IFeature)c.FirstFeature(); f != null; f = (IFeature)f.GetNextFeature())
        if (f.GetTypeName2() == "RefPlane") { if (i == k) return f; i++; }
    return null;
};
// CreateMate returns null on SOLIDWORKS 2026; AddMate5 with the two entities selected (mark 1) works.
Func<int, object, object, int, bool, double, double, double, double, double, double, string> Mate =
    delegate(int type, object a, object b, int align, bool flip, double dist, double upper, double lower, double ang, double angUp, double angLow)
{
    doc.ClearSelection2(true);
    var sd = ((ISelectionMgr)doc.SelectionManager).CreateSelectData(); sd.Mark = 1;
    bool s1 = a is IFeature ? ((IFeature)a).Select2(true, 1) : ((IEntity)a).Select4(true, sd);
    bool s2 = b is IFeature ? ((IFeature)b).Select2(true, 1) : ((IEntity)b).Select4(true, sd);
    int err;
    var m = asm.AddMate5(type, align, flip, dist, upper, lower, 1, 1, ang, angUp, angLow, false, false, 0, out err);
    doc.ClearSelection2(true);
    return m != null ? "ok" : "FAILED " + (swAddMateError_e)err + " (selected " + s1 + "/" + s2 + ")";
};
int CO = (int)swMateType_e.swMateCOINCIDENT, CON = (int)swMateType_e.swMateCONCENTRIC;
int DI = (int)swMateType_e.swMateDISTANCE, AN = (int)swMateType_e.swMateANGLE;
int ANTI = (int)swMateAlign_e.swMateAlignANTI_ALIGNED, ALIGN = (int)swMateAlign_e.swMateAlignALIGNED, CLOSE = (int)swMateAlign_e.swMateAlignCLOSEST;
double D = Math.PI / 180;

doc.Extension.StartRecordingUndoObject();
// Slider: the carriage's back face (-X) on the stage's front face (+X), centred, with its travel limited.
log.AppendLine("slider faces: " + Mate(CO, Face(car, new double[] { -1, 0, 0 }), Face(stage, new double[] { 1, 0, 0 }), ANTI, false, 0, 0, 0, 0, 0, 0));
log.AppendLine("slider centre: " + Mate(CO, Plane(car, 0), Plane(stage, 0), ALIGN, false, 0, 0, 0, 0, 0, 0));
// flip = true: without it the limit solved BELOW the frame (2026-12-15).
log.AppendLine("slider travel: " + Mate(DI, Plane(car, 1), Plane(frame, 1), CLOSE, true,
    carriageHomeAboveFrame * IN, (carriageHomeAboveFrame + travel) * IN, carriageHomeAboveFrame * IN, 0, 0, 0));
// Hinge: pivot holes concentric, centred, angle limited.
log.AppendLine("hinge pivot: " + Mate(CON, Face(arm, null), Face(car, null), CLOSE, false, 0, 0, 0, 0, 0, 0));
log.AppendLine("hinge centre: " + Mate(CO, Plane(arm, 0), Plane(car, 0), ALIGN, false, 0, 0, 0, 0, 0, 0));
log.AppendLine("hinge range: " + Mate(AN, Plane(arm, 1), Plane(car, 1), CLOSE, false, 0, 0, 0,
    armHomeDeg * D, armMaxDeg * D, armMinDeg * D));
doc.Extension.FinishRecordingUndoObject2("Concept mates", false);
doc.EditRebuild3();
doc.GraphicsRedraw2();
```

Then run pattern 4 at the home pose: every block must be where it was added. If a slider landed on the wrong side
(far below the floor, say), delete that limit mate (`MateGroup` › `LimitDistanceN`), put the block back with its
home transform, and add the mate again with `flip` the other way.

List the mates and the names of their driving values (needed for pattern 3b):

```csharp
for (var f = (IFeature)doc.FirstFeature(); f != null; f = (IFeature)f.GetNextFeature())
    if (f.GetTypeName2() == "MateGroup")
        for (var m = (IFeature)f.GetFirstSubFeature(); m != null; m = (IFeature)m.GetNextSubFeature())
        {
            string dims = "";
            for (var dd = (IDisplayDimension)m.GetFirstDisplayDimension(); dd != null; dd = (IDisplayDimension)m.GetNextDisplayDimension(dd))
                dims += " " + dd.GetDimension2(0).FullName;
            log.AppendLine(m.Name + " [" + m.GetTypeName2() + "]" + dims);
        }
```

### 3b. Show a pose

With mates, a pose is set through the limit mates' values (`D1@LimitDistance1`, `D1@LimitAngle1`, from the list
above), not by moving blocks: moving a mated block is undone by the next rebuild. A value outside the limits is
refused (return 2) and the block stays put. Angles are from the arm's home angle; positive lifted the arm in the
test concept, but check the tip with pattern 4 the first time.

```csharp
double lift = 30, deg = 20;                                       // edit: the pose
double carriageHomeAboveFrame = 14;                               // edit: as in pattern 3
const double IN = 0.0254;
var opt = (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration;
int r1 = ((IDimension)doc.Parameter("D1@LimitDistance1")).SetSystemValue3((carriageHomeAboveFrame + lift) * IN, opt, null);   // edit: names
int r2 = ((IDimension)doc.Parameter("D1@LimitAngle1")).SetSystemValue3(deg * Math.PI / 180, opt, null);
doc.EditRebuild3();
doc.GraphicsRedraw2();
log.AppendLine("lift " + lift + " in" + (r1 == 0 ? "" : " REFUSED (outside the travel)") + ", arm " + deg + " deg" + (r2 == 0 ? "" : " REFUSED"));
```

Blocks that aren't mated (a quick check before pattern 3) can still be placed by setting `comp.Transform2`: rotation
rows `{ c, s, 0, -s, c, 0, 0, 0, 1 }`, then the new centre in metres, then `1, 0, 0, 0`. For an arm that swings θ
about a pivot, the new centre is the pivot plus the home offset rotated by θ (checked 2026-12-15: a 12" arm at 35°
put its tip within 0.01" of the hand numbers).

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

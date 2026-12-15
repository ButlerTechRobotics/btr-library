using System;
using System.IO;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

// Builds a two-plate test gearbox for BTR Library's Shift+A in the running SOLIDWORKS.
internal static class Program
{
    const double IN = 0.0254;

    [STAThread]
    public static int Main(string[] args)
    {
        string folder = args.Length > 0 ? args[0] : Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "BTR Test Gearbox");
        // Optional name prefix: SOLIDWORKS won't open two files with the same name, so a second copy needs other names.
        string pre = args.Length > 1 ? args[1] + " " : "";
        Directory.CreateDirectory(folder);

        ISldWorks app;
        try { app = (ISldWorks)Marshal.GetActiveObject("SldWorks.Application"); }
        catch { Console.WriteLine("SOLIDWORKS isn't running."); return 1; }
        return Run(app, folder, pre);
    }

    /// <summary>Builds the gearbox in <paramref name="app"/> (a probe can pass its own background SOLIDWORKS).</summary>
    public static int Run(ISldWorks app, string folder, string pre)
    {
        Directory.CreateDirectory(folder);

        string partTpl = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
        string asmTpl = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly);
        Console.WriteLine("Part template: " + partTpl);
        Console.WriteLine("Assembly template: " + asmTpl);
        if (!File.Exists(partTpl) || !File.Exists(asmTpl)) { Console.WriteLine("Default templates not set."); return 2; }

        // Layout (inches), plate centred on its origin, 6 x 4 x 0.25. Motor centre (-1.25, 0), shaft (0.25, 0): C-C 1.5".
        double mx = -1.25, sx = 0.25;
        var corners = new[] { new[] { -2.625, -1.625 }, new[] { 2.625, -1.625 }, new[] { -2.625, 1.625 }, new[] { 2.625, 1.625 } };
        const double bolt = 0.201, bearing = 1.125, motorCenter = 1.1;

        string plateA = Path.Combine(folder, pre + "Plate A (motor side).SLDPRT");
        string plateB = Path.Combine(folder, pre + "Plate B (outer).SLDPRT");

        MakePlate(app, partTpl, plateA, sk =>
        {
            Hole(sk, mx, 0, motorCenter);
            for (int i = 0; i < 4; i++)                     // Kraken X60: #10 holes on a 2" circle, at 45 degrees
            {
                double a = Math.PI / 4 + i * Math.PI / 2;
                Hole(sk, mx + Math.Cos(a), Math.Sin(a), bolt);
            }
            Hole(sk, sx, 0, bearing);
            foreach (var c in corners) Hole(sk, c[0], c[1], bolt);
        });
        MakePlate(app, partTpl, plateB, sk =>
        {
            Hole(sk, sx, 0, bearing);
            foreach (var c in corners) Hole(sk, c[0], c[1], bolt);
        });

        // Assembly: plate A at z 0..0.25, plate B at z 1.75..2.0 (1.5" gap), both fixed.
        string asmPath = Path.Combine(folder, pre + "Test Gearbox.SLDASM");
        var asmDoc = (IModelDoc2)app.NewDocument(asmTpl, 0, 0, 0);
        var asm = (IAssemblyDoc)asmDoc;
        int e = 0, w = 0;
        foreach (var (path, z) in new[] { (plateA, 0.0), (plateB, 1.75) })
        {
            app.DocumentVisible(false, (int)swDocumentTypes_e.swDocPART);
            var part = (IModelDoc2)app.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref e, ref w);
            app.DocumentVisible(true, (int)swDocumentTypes_e.swDocPART);
            app.ActivateDoc3(asmDoc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref e);
            var comp = asm.AddComponent5(path, (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig, "", false, "", 0, 0, z * IN);
            if (comp == null) { Console.WriteLine("Couldn't add " + path); return 3; }
            asmDoc.ClearSelection2(true);
            comp.Select4(false, null, false);
            asm.FixComponent();
            asmDoc.ClearSelection2(true);
            app.CloseDoc(part.GetTitle());
        }
        asmDoc.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
        asmDoc.ViewZoomtofit2();
        asmDoc.EditRebuild3();
        if (!asmDoc.Extension.SaveAs(asmPath, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref e, ref w))
        { Console.WriteLine("Assembly save failed, error " + e); return 4; }
        Console.WriteLine("Saved " + asmPath);
        return 0;
    }

    static void Hole(ISketchManager sk, double x, double y, double dia) => sk.CreateCircleByRadius(x * IN, y * IN, 0, dia * IN / 2);

    static void MakePlate(ISldWorks app, string tpl, string path, Action<ISketchManager> holes)
    {
        // Visible on purpose: sketching in a hidden document threw RPC_E_SERVERFAULT in CreateCenterRectangle (SW 2026).
        var doc = (IModelDoc2)app.NewDocument(tpl, 0, 0, 0);
        try
        {
            IFeature front = null;
            for (var f = (IFeature)doc.FirstFeature(); f != null; f = (IFeature)f.GetNextFeature())
                if (f.GetTypeName2() == "RefPlane") { front = f; break; }
            doc.ClearSelection2(true);
            front.Select2(false, 0);
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            sk.AddToDB = true;
            sk.DisplayWhenAdded = false;
            sk.CreateCornerRectangle(-3 * IN, -2 * IN, 0, 3 * IN, 2 * IN, 0);
            holes(sk);
            sk.AddToDB = false;
            var feat = doc.FeatureManager.FeatureExtrusion2(true, false, false, (int)swEndConditions_e.swEndCondBlind, 0, 0.25 * IN, 0,
                false, false, false, false, 0, 0, false, false, false, false, true, true, true, (int)swStartConditions_e.swStartSketchPlane, 0, false);
            if (feat == null) throw new Exception("Extrude failed for " + path);
            doc.ForceRebuild3(false);
            int e = 0, w = 0;
            if (!doc.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref e, ref w))
                throw new Exception("Save failed for " + path + ", error " + e);
            Console.WriteLine("Saved " + path);
        }
        finally { app.CloseDoc(doc.GetTitle()); }
    }
}

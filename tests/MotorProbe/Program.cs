using System;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using BtrLibrary;

class P
{
    const double In = 0.0254;
    static double[] Pt(ISldWorks app, IComponent2 c, double x, double y, double z)
    {
        var mu = (IMathUtility)app.GetMathUtility();
        var p = (IMathPoint)mu.CreatePoint(new[] { x, y, z });
        return (double[])((IMathPoint)p.MultiplyTransform(c.Transform2)).ArrayData;
    }
    static void Main()
    {
        var app = (ISldWorks)Marshal.GetActiveObject("SldWorks.Application");
        var doc = (IModelDoc2)app.ActiveDoc;
        var asm = (IAssemblyDoc)doc;
        var comps = ((object[])asm.GetComponents(true)).Cast<IComponent2>().ToList();
        var old = comps.First(c => c.Name2.Contains("Kraken"));
        var plateA = comps.First(c => c.Name2.StartsWith("Plate A"));
        var plateB = comps.First(c => c.Name2.StartsWith("Plate B"));

        var ga = Geo.Collect(app, plateA);
        var centre = ga.Rounds.Where(r => r.Concave && Math.Abs(r.R - 0.55 * In) < 0.0003).First();
        var bolt = ga.Rounds.First(r => r.Concave && Math.Abs(r.R - 0.1005 * In) < 0.0003 && Math.Abs(r.AxisDistance(centre.O) - In) < 0.0006);
        var gb = Geo.Collect(app, plateB);
        var bMid = gb.Rounds.First(r => r.Concave && r.R > 0.5 * In).Mid;
        var face = centre.Ends.OrderByDescending(e => V.Dot(e.N, V.Sub(centre.Mid, bMid))).First();
        Console.WriteLine($"plate face: normal ({face.N[0]:0.0},{face.N[1]:0.0},{face.N[2]:0.0}) at z {face.P[2] / In:0.000}; plate B is at z {bMid[2] / In:0.000}");

        var mount = new MotorMount { Center = centre, BoltHole = bolt, Face = face, CircleIn = 2.0 };
        var comp = asm.AddComponent5(old.GetPathName(), 0, "", false, "", 0.3, 0.3, -0.3) as IComponent2;
        if (comp == null) { Console.WriteLine("couldn't add the test motor"); return; }
        Console.WriteLine("test motor: " + comp.Name2);
        string err = null;
        try
        {
            err = Motors.Mate(app, doc, comp, mount);
            doc.EditRebuild3();
            Console.WriteLine("Mate result: " + (err ?? "ok"));
            var tip = Pt(app, comp, 0, 0, 2.701 * In);
            var rear = Pt(app, comp, 0, 0, -1.708 * In);
            var front = Pt(app, comp, 0, 0, 1.230 * In);
            Func<double[], double> side = p => V.Dot(V.Sub(p, face.P), face.N) / In;   // + = outside (motor side)
            Console.WriteLine($"shaft tip: {side(tip):0.000}\"  front face: {side(front):0.000}\"  rear: {side(rear):0.000}\"  (+ outside, - into the gearbox)");
            Console.WriteLine($"axis offset from plate hole: {centre.AxisDistance(tip) / In:0.0000}\"");
            // mates of the test motor
            var f = (IFeature)doc.FirstFeature();
            while (f != null)
            {
                if (f.GetTypeName2() == "MateGroup")
                    for (var m = (IFeature)f.GetFirstSubFeature(); m != null; m = (IFeature)m.GetNextSubFeature())
                        if (m.GetSpecificFeature2() is IMate2 mate &&
                            Enumerable.Range(0, mate.GetMateEntityCount()).Any(i => mate.MateEntity(i).ReferenceComponent?.Name2 == comp.Name2))
                        {
                            bool w; int code = m.GetErrorCode2(out w);
                            Console.WriteLine($"  {m.Name}: {((swMateType_e)mate.Type).ToString().Replace("swMate", "")} {(code == 0 ? "ok" : ((swFeatureError_e)code).ToString())}");
                        }
                f = (IFeature)f.GetNextFeature();
            }
        }
        finally
        {
            doc.ClearSelection2(true);
            comp.Select4(false, null, false);
            doc.Extension.DeleteSelection2((int)swDeleteSelectionOptions_e.swDelete_Absorbed);
            doc.EditRebuild3();
            bool gone = !((object[])asm.GetComponents(true)).Cast<IComponent2>().Any(c => c.Name2 == comp.Name2);
            Console.WriteLine("test motor deleted: " + gone);
        }
    }
}

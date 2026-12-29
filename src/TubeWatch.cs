using System;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace BtrLibrary
{
    /// <summary>
    /// Runs TubeCheck after the active assembly rebuilds (e.g. after the layout sketch is edited) and when another
    /// document becomes active. The SOLIDWORKS events only start a short timer; the check itself runs from the timer on
    /// the UI thread once things are quiet, never inside the event, and never while a sketch is open or the pane is busy.
    /// </summary>
    internal sealed class TubeWatch : IDisposable
    {
        private readonly SldWorks _app;
        private readonly Action<IModelDoc2, TubeCheck.Report> _show;
        private readonly Timer _timer = new Timer { Interval = 900 };
        private AssemblyDoc _assy;

        /// <summary>Above zero while the pane runs a command (the build rebuilds many times; check once at the end).</summary>
        public static int Busy;

        /// <summary>The add-in's watcher (UI thread only).</summary>
        public static TubeWatch Current;

        public TubeWatch(ISldWorks app, Action<IModelDoc2, TubeCheck.Report> show)
        {
            _app = (SldWorks)app;
            _show = show;
            _timer.Tick += (s, e) => Tick();
            Current = this;
            _app.ActiveModelDocChangeNotify += OnActiveDoc;
            OnActiveDoc();
        }

        /// <summary>Check again soon (also called by the pane after its own commands).</summary>
        public void Soon()
        {
            _timer.Stop();
            _timer.Start();
        }

        private int OnActiveDoc()
        {
            try
            {
                if (_assy != null) _assy.RegenPostNotify2 -= OnRegen;
                _assy = _app.ActiveDoc as AssemblyDoc;
                if (_assy != null) _assy.RegenPostNotify2 += OnRegen;
                Soon();
            }
            catch { }
            return 0;
        }

        private int OnRegen(object stopFeature)
        {
            Soon();
            return 0;
        }

        private void Tick()
        {
            _timer.Stop();
            try
            {
                var doc = _app.ActiveDoc as IModelDoc2;
                if (Busy > 0 || doc != null && doc.SketchManager.ActiveSketch != null) { Soon(); return; }
                if (!(doc is IAssemblyDoc)) { _show(null, new TubeCheck.Report()); return; }
                _show(doc, TubeCheck.Check(_app, doc));
            }
            catch (Exception ex) { MateLog.Write("tube watch: " + ex.Message); }
        }

        public void Dispose()
        {
            if (Current == this) Current = null;
            _timer.Stop();
            _timer.Dispose();
            try
            {
                _app.ActiveModelDocChangeNotify -= OnActiveDoc;
                if (_assy != null) _assy.RegenPostNotify2 -= OnRegen;
            }
            catch { }
            _assy = null;
        }
    }
}

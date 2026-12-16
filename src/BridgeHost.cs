using System;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace BtrLibrary
{
    /// <summary>Starts and stops the Claude bridge for the add-in, and runs its SOLIDWORKS calls on the UI thread.</summary>
    internal static class BridgeHost
    {
        private static Bridge _bridge;
        private static ISldWorks _app;
        private static LibraryPane _pane;

        /// <summary>How long a tool waits for SOLIDWORKS (a modal dialog or a long rebuild holds the UI thread).</summary>
        public static readonly TimeSpan UiTimeout = TimeSpan.FromMinutes(2);

        public static bool Running => _bridge != null;
        public static string Url => _bridge?.Url;

        public static void Attach(ISldWorks app, LibraryPane pane)
        {
            _app = app;
            _pane = pane;
            if (Settings.Bridge) Start();
        }

        public static void Detach()
        {
            Stop();
            _app = null;
            _pane = null;
        }

        /// <summary>Returns null when it started, else why not.</summary>
        public static string Start()
        {
            if (_bridge != null) return null;
            if (_app == null || _pane == null) return "SOLIDWORKS isn't connected.";
            var tools = new BridgeTools(_app, () => _pane?.Items ?? new System.Collections.Generic.List<LibraryItem>(), OnUi, Status);
            var b = new Bridge(Settings.BridgePort, Settings.BridgeToken, tools);
            try { b.Start(); }
            catch (Exception ex)
            {
                BridgeLog.Write("start failed: " + ex.Message);
                return $"Port {Settings.BridgePort} is in use or blocked ({ex.Message}).";
            }
            _bridge = b;
            BridgeLog.Write("listening on " + b.Url);
            return null;
        }

        public static void Stop()
        {
            if (_bridge == null) return;
            _bridge.Dispose();
            _bridge = null;
            BridgeLog.Write("stopped");
        }

        public static string Restart()
        {
            Stop();
            return Start();
        }

        public static string SetupCommand() => Bridge.SetupCommand(Settings.BridgePort, Settings.BridgeToken);

        private static object OnUi(Func<object> f)
        {
            var pane = _pane;
            if (pane == null || pane.IsDisposed || !pane.IsHandleCreated)
                throw new InvalidOperationException("The BTR pane isn't loaded in SOLIDWORKS.");
            if (!pane.InvokeRequired) return f();
            // Catch on the UI thread: an exception escaping a BeginInvoke delegate is ALSO raised on the UI thread, where
            // WinForms shows its "Unhandled exception" dialog inside SOLIDWORKS (2026-12-15, a failing run_csharp).
            Exception failed = null;
            Func<object> safe = () => { try { return f(); } catch (Exception ex) { failed = ex; return null; } };
            var ar = pane.BeginInvoke(safe);
            if (!ar.AsyncWaitHandle.WaitOne(UiTimeout))
                throw new TimeoutException("SOLIDWORKS is busy (a dialog may be open, or it's rebuilding). " +
                    "The command will still run once it's free; check with solidworks_status before retrying.");
            var result = pane.EndInvoke(ar);
            if (failed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
            return result;
        }

        private static void Status(string text)
        {
            var pane = _pane;
            if (pane == null || pane.IsDisposed || !pane.IsHandleCreated) return;
            try { pane.BeginInvoke((Action)(() => pane.ShowStatus(text))); } catch { }
        }
    }
}

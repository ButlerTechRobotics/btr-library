using System;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// A (assemblies and parts) and Shift+A (assemblies) in the graphics area, like FRCShaper. A thread keyboard hook on SOLIDWORKS' own UI
    /// thread (the add-in is loaded on it), so it only ever sees SOLIDWORKS' keys, and only acts when the graphics
    /// view has focus: never while typing in a box, a dialog or the FeatureManager tree.
    /// </summary>
    internal sealed class Hotkeys : IDisposable
    {
        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr GetFocus();
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern short GetKeyState(int key);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private const int WH_KEYBOARD = 2, HC_ACTION = 0;
        private const int VK_A = 0x41, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;

        private readonly ISldWorks _app;
        private readonly HookProc _proc;      // kept alive for the hook's lifetime
        private readonly IntPtr _hook;
        private readonly Action<Action> _post;
        public Action Search, AutoAssemble, SketchPattern;

        /// <param name="post">Runs an action after the hook returns (e.g. Control.BeginInvoke).</param>
        public Hotkeys(ISldWorks app, Action<Action> post)
        {
            _app = app;
            _post = post;
            _proc = Proc;
            _hook = SetWindowsHookEx(WH_KEYBOARD, _proc, IntPtr.Zero, GetCurrentThreadId());
        }

        private IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                long lp = lParam.ToInt64();
                bool down = (lp & 0x80000000L) == 0, repeat = (lp & 0x40000000L) != 0;
                if (code == HC_ACTION && down && !repeat && wParam.ToInt32() == VK_A && Settings.Hotkeys
                    && !Pressed(VK_CONTROL) && !Pressed(VK_MENU) && GraphicsHasFocus(out bool assembly, out bool sketching))
                {
                    // In a sketch, plain A is SOLIDWORKS' line/arc toggle: leave it. Shift+A draws a sketch pattern.
                    if (sketching)
                    {
                        if (!Pressed(VK_SHIFT) || SketchPattern == null) return CallNextHookEx(_hook, code, wParam, lParam);
                        _post(SketchPattern);
                        return (IntPtr)1;
                    }
                    // A in a part opens the tools (Lighten); Shift+A is assembly-only.
                    bool shift = Pressed(VK_SHIFT);
                    if (shift && !assembly) return CallNextHookEx(_hook, code, wParam, lParam);
                    var act = shift ? AutoAssemble : Search;
                    if (act != null) { _post(act); return (IntPtr)1; }   // swallow the key
                }
            }
            catch { /* never break typing in SOLIDWORKS */ }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        private static bool Pressed(int vk) => (GetKeyState(vk) & 0x8000) != 0;

        private bool GraphicsHasFocus(out bool assembly, out bool sketching)
        {
            assembly = false; sketching = false;
            if (!(_app.ActiveDoc is IModelDoc2 doc)) return false;
            int type = doc.GetType();
            assembly = type == (int)swDocumentTypes_e.swDocASSEMBLY;
            if (!assembly && type != (int)swDocumentTypes_e.swDocPART) return false;
            sketching = doc.SketchManager?.ActiveSketch != null;
            if (!(doc.ActiveView is IModelView view)) return false;
            var h = new IntPtr(view.GetViewHWndx64());
            var f = GetFocus();
            return f != IntPtr.Zero && (f == h || IsChild(h, f));
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        }
    }
}

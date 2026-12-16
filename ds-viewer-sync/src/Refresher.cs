// Asks DS Viewer to reload after another PC changed something, by sending it its own "Refresh Patient" command.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DsvCompanion
{
    public class Refresher
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput i);
        const int RefreshPatient = 42802;   // the two-arrows button; also reloads the open study
        public enum State { NotRunning, Busy, Free }

        static IntPtr MainWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) => { if (!IsWindowVisible(h)) return true; var s = new StringBuilder(64); GetClassName(h, s, 64); if (s.ToString() == "DSViewerCls" || s.ToString() == "HandyDentistCls") { found = h; return false; } return true; }, IntPtr.Zero);
            return found;
        }
        static double IdleSeconds() { var i = new LastInput { Size = 8 }; return GetLastInputInfo(ref i) ? (uint)(Environment.TickCount - (int)i.Time) / 1000.0 : 0; }
        // Busy: a window of DS Viewer is waiting for an answer, the image editor is open, or something was saved just now.
        public static State Look(DsServer srv)
        {
            var h = MainWindow(); if (h == IntPtr.Zero) return State.NotRunning; if (!IsWindowEnabled(h)) return State.Busy;
            foreach (var p in Process.GetProcessesByName("DSViewerImage")) { p.Dispose(); return State.Busy; }
            return (DateTime.UtcNow - srv.LastWrite).TotalSeconds < 8 ? State.Busy : State.Free;
        }
        // No study on screen and nobody touching the PC: refreshing cannot disturb anyone.
        public static bool MayRefreshAlone(DsServer srv) { return Look(srv) == State.Free && srv.OpenStudy == 0 && IdleSeconds() > 3; }
        public static bool Refresh(DsServer srv) { var h = MainWindow(); return h != IntPtr.Zero && Look(srv) == State.Free && PostMessage(h, 0x111, new IntPtr(RefreshPatient), IntPtr.Zero); }
    }
}

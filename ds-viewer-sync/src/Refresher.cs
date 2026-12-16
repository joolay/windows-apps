// Asks DS Viewer to reload after another PC changed something, by sending it its own "Refresh Patient" command.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int n);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder s, ref int n);
        const int RefreshPatient = 42802;   // the two-arrows button; also reloads the open study
        public enum State { NotRunning, Busy, Free }

        static IntPtr MainWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) => { if (!IsWindowVisible(h)) return true; var s = new StringBuilder(64); GetClassName(h, s, 64); if (s.ToString() == "DSViewerCls" || s.ToString() == "HandyDentistCls") { found = h; return false; } return true; }, IntPtr.Zero);
            return found;
        }
        static double IdleSeconds() { var i = new LastInput { Size = 8 }; return GetLastInputInfo(ref i) ? (uint)(Environment.TickCount - (int)i.Time) / 1000.0 : 0; }
        static string Class(IntPtr h) { var s = new StringBuilder(64); GetClassName(h, s, 64); return s.ToString(); }
        static string ProgramOf(uint pid) { var h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return ""; try { var s = new StringBuilder(1024); int n = 1024; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : ""; } finally { CloseHandle(h); } }
        // DS Viewer takes X-rays and photos with separate programs from its own folder: Camera.exe, Sensor\*.exe, Scanner\*.exe. Is this one of them?
        public static bool Takes(string program, string folder)
        {
            if (program == "" || folder == "" || !program.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) return false; var r = program.Substring(folder.Length + 1).ToLowerInvariant();
            return r == "camera.exe" || r == "dsviewerimage.exe" || r.StartsWith("sensor\\") || r.StartsWith("scanner\\");
        }
        static bool JustStarted(string folder)
        {
            var names = new List<string> { "Camera" }; foreach (var d in new[] { "Sensor", "Scanner" }) try { foreach (var f in Directory.GetFiles(Path.Combine(folder, d), "*.exe", SearchOption.AllDirectories)) names.Add(Path.GetFileNameWithoutExtension(f)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            bool r = false; foreach (var n in names) foreach (var p in Process.GetProcessesByName(n)) { try { if ((DateTime.Now - p.StartTime).TotalSeconds < 20) r = true; } catch (Exception) { } p.Dispose(); } return r;      // its window may take a moment
        }
        // Somebody is taking an X-ray or photo, or typing details: a capture program has its window open, DS Viewer shows a dialog, or the comment of an image is being edited.
        static bool Working(IntPtr main)
        {
            uint own; GetWindowThreadProcessId(main, out own); string exe = ProgramOf(own), folder = exe == "" ? "" : Path.GetDirectoryName(exe); bool r = false; var seen = new Dictionary<uint, bool>();
            EnumWindows((h, l) => { if (h == main || !IsWindowVisible(h)) return true; uint p; GetWindowThreadProcessId(h, out p); if (p == own) { if (Class(h) == "#32770") r = true; } else { bool t; if (!seen.TryGetValue(p, out t)) seen[p] = t = Takes(ProgramOf(p), folder); if (t) r = true; } return !r; }, IntPtr.Zero);
            if (!r) EnumChildWindows(main, (h, l) => { if (IsWindowVisible(h) && IsWindowEnabled(h) && Class(h).IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0 && (GetWindowLong(h, -16) & 0x804) == 4) r = true; return !r; }, IntPtr.Zero);      // several lines, not read-only
            return r || folder != "" && JustStarted(folder);
        }
        // Busy: a window of DS Viewer is waiting for an answer, an X-ray or photo is being taken, details are being typed, the image editor is open, or something was saved just now.
        public static State Look(DsServer srv)
        {
            var h = MainWindow(); if (h == IntPtr.Zero) return State.NotRunning; if (!IsWindowEnabled(h)) return State.Busy;
            foreach (var p in Process.GetProcessesByName("DSViewerImage")) { p.Dispose(); return State.Busy; }
            if (Working(h)) return State.Busy;
            return (DateTime.UtcNow - srv.LastWrite).TotalSeconds < 8 ? State.Busy : State.Free;
        }
        // No study on screen and nobody touching the PC: refreshing cannot disturb anyone.
        public static bool MayRefreshAlone(DsServer srv) { return Look(srv) == State.Free && srv.OpenStudy == 0 && IdleSeconds() > 3; }
        // A new patient has arrived: also with a study open, which is then loaded again, but not under somebody's hands.
        public static bool MayRefreshSoon(DsServer srv) { return Look(srv) == State.Free && IdleSeconds() > (srv.OpenStudy == 0 ? 3 : 10); }
        public static bool Refresh(DsServer srv) { var h = MainWindow(); return h != IntPtr.Zero && Look(srv) == State.Free && PostMessage(h, 0x111, new IntPtr(RefreshPatient), IntPtr.Zero); }
    }
}

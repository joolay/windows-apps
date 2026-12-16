// The drives of this PC as shown on the Storage page and the Overview: which one holds the database, and which others could.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DsvCompanion
{
    class DriveFact
    {
        public string Letter, Label = "", Path = "", Note = ""; public long Free, Total; public bool Here, Old, Usb, Fits;
        public bool Low { get { return Free < Care.Low; } }
        public string Name { get { return Letter + (Label == "" ? "" : "  " + Label); } }
        public string Space { get { return Care.Size(Free) + " free of " + Care.Size(Total); } }
        public const string Folder = "DS Viewer Sync Data";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFile(string n, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr t);
        [DllImport("kernel32.dll")] static extern bool DeviceIoControl(IntPtr h, uint code, byte[] i, int ni, byte[] o, int no, out int got, IntPtr ov);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        // Windows calls a large USB drive "fixed", so the drive itself is asked how it is connected (7 = USB); needs no special rights
        static bool OnUsb(string letter)
        {
            IntPtr h = CreateFile("\\\\.\\" + letter, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h == new IntPtr(-1)) return false;
            try { var o = new byte[1024]; int n; return DeviceIoControl(h, 0x2D1400, new byte[12], 12, o, o.Length, out n, IntPtr.Zero) && n >= 32 && BitConverter.ToInt32(o, 28) == 7; } finally { CloseHandle(h); }
        }
        // the drive in use first, then the others inside the PC, then USB; network and CD drives cannot hold the database and are left out
        public static List<DriveFact> All(string root, string old, long used)
        {
            var l = new List<DriveFact>(); string now = Path2(root), was = string.IsNullOrEmpty(old) || DataPlace.Same(old, root) || !File.Exists(System.IO.Path.Combine(old, "companion.db")) ? "" : Path2(old); long need = used + used / 20 + (1L << 30);
            foreach (var d in DriveInfo.GetDrives())
                try
                {
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable || !d.IsReady) continue; string n = d.Name.TrimEnd('\\');
                    var f = new DriveFact { Letter = n, Label = d.VolumeLabel ?? "", Free = d.AvailableFreeSpace, Total = d.TotalSize, Here = Same(n, now), Old = Same(n, was), Usb = d.DriveType == DriveType.Removable || OnUsb(n) };
                    f.Fits = f.Free >= need; f.Path = f.Here ? root : f.Old ? old : f.Letter + "\\" + Folder;
                    f.Note = f.Here ? root + "  ·  " + Care.Size(used) + " used by the database and images" : f.Old ? "The old copy is still in " + old : !f.Fits ? "Too little room for the database (" + Care.Size(need) + " needed)" : f.Usb ? "Good for a second backup or the archive" : "Has room for the database"; l.Add(f);
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            l.Sort((a, b) => { int x = Rank(a).CompareTo(Rank(b)); return x != 0 ? x : string.CompareOrdinal(a.Letter, b.Letter); }); return l;
        }
        static int Rank(DriveFact f) { return f.Here ? 0 : f.Usb ? 2 : 1; }
        static string Path2(string p) { return System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(p)).TrimEnd('\\'); }
        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    // Looks at the drives in the background: a sleeping or broken drive can take seconds to answer and must not hold up the window.
    class DriveWatch
    {
        public volatile List<DriveFact> List = new List<DriveFact>(); volatile bool busy; DateTime last = DateTime.MinValue;
        public void Look(string root, string old, long used, int seconds)
        {
            if (busy || (DateTime.UtcNow - last).TotalSeconds < seconds) return; busy = true; last = DateTime.UtcNow;
            ThreadPool.QueueUserWorkItem(o => { try { List = DriveFact.All(root, old, used); } catch (Exception) { } finally { busy = false; } });
        }
        public void Again() { last = DateTime.MinValue; }
    }

    class DriveRow : Card
    {
        public DriveFact Fact; public readonly FlatBtn Act = new FlatBtn(); string shown = "";
        public DriveRow() { Corner = 10; Act.Font = new Font("Segoe UI", 9.5f); TrayForm.Put(this, Act, 518, 21, 126, 34); AccessibleRole = AccessibleRole.Grouping; }
        public void Display(DriveFact f, bool idle)
        {
            Fact = f; Act.Text = f.Here ? "Open folder" : f.Old ? "Delete old copy" : "Move here..."; Act.Visible = f.Here || f.Old || f.Fits && !f.Usb; Act.Enabled = idle || f.Here; Act.AccessibleName = Act.Text + " " + f.Letter;
            string s = f.Name + "|" + f.Space + "|" + f.Note + "|" + f.Here + f.Low + f.Usb; if (s == shown) return; shown = s; BackColor = f.Here ? Look.C(0xEFF7F7) : Color.White; Edge = f.Here ? Look.Main : Look.Line; AccessibleName = f.Name + (f.Here ? ", database is here" : "") + ", " + f.Space + (f.Low ? ", low on space" : "") + ". " + f.Note; Invalidate(true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); if (Fact == null) return; var g = e.Graphics; float k = g.DpiX / 96; Func<int, int> z = v => (int)Math.Round(v * k); var f = Fact; const TextFormatFlags T = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            if (f.Here) { g.SmoothingMode = SmoothingMode.AntiAlias; using (var p = Look.Round(new Rectangle(1, 1, Width - 3, Height - 3), z(18))) using (var n = new Pen(Look.Main)) g.DrawPath(n, p); g.SmoothingMode = SmoothingMode.Default; }
            using (var i = Look.Icons(16f)) TextRenderer.DrawText(g, f.Usb ? Look.Usb : Look.Disk, i, new Point(z(15), z(27)), f.Here ? Look.Main : Look.Soft, T);
            int right = z(504); int x = z(52), y = z(8); using (var b = Look.Bold(10.5f)) using (var small = Look.Bold(8.5f)) using (var normal = new Font("Segoe UI", 9.5f))
            {
                int sw = TextRenderer.MeasureText(g, f.Space, normal, Size.Empty, T).Width; TextRenderer.DrawText(g, f.Space, normal, new Point(right - sw, y + z(1)), Look.Soft, T);
                var tags = new List<Tuple<string, Color, Color>>(); if (f.Here) tags.Add(Tuple.Create("Database is here", Look.Main, Color.White)); if (f.Low) tags.Add(Tuple.Create("Low on space", Look.C(0xFBECD9), Look.C(0x6B3F06))); if (f.Usb) tags.Add(Tuple.Create("USB, not advised", Look.C(0xE6ECEE), Look.Soft));
                int tw = 0; foreach (var t in tags) tw += TextRenderer.MeasureText(g, t.Item1, small, Size.Empty, T).Width + z(26); int room = right - sw - z(10) - tw - x, nw = Math.Min(Math.Max(room, z(30)), TextRenderer.MeasureText(g, f.Name, b, Size.Empty, T).Width + 1);
                TextRenderer.DrawText(g, f.Name, b, new Rectangle(x, y, nw, z(22)), Look.Ink, T | TextFormatFlags.EndEllipsis); int at = x + nw + z(9);
                foreach (var t in tags) { int w = TextRenderer.MeasureText(g, t.Item1, small, Size.Empty, T).Width + z(18); g.SmoothingMode = SmoothingMode.AntiAlias; using (var p = Look.Round(new Rectangle(at, y, w, z(20)), z(20))) using (var q = new SolidBrush(t.Item2)) g.FillPath(q, p); g.SmoothingMode = SmoothingMode.Default; TextRenderer.DrawText(g, t.Item1, small, new Rectangle(at, y, w, z(20)), t.Item3, T | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); at += w + z(8); }
                Meter(g, new Rectangle(x, z(36), right - x, z(8)), f); TextRenderer.DrawText(g, f.Note, normal, new Rectangle(x, z(50), right - x, z(20)), f.Here ? Look.Ink : Look.Soft, T | TextFormatFlags.PathEllipsis);
            }
        }
        // how full a drive is
        public static void Meter(Graphics g, Rectangle r, DriveFact f)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; using (var p = Look.Round(r, r.Height)) using (var b = new SolidBrush(Look.Line)) g.FillPath(b, p); double part = f.Total <= 0 ? 0 : Math.Max(0, Math.Min(1, 1 - (double)f.Free / f.Total));
            if (part > 0) using (var p = Look.Round(new Rectangle(r.X, r.Y, Math.Max(r.Height + 1, (int)(r.Width * part)), r.Height), r.Height)) using (var b = new SolidBrush(f.Low ? Look.C(0xAD5D0C) : Look.Main)) g.FillPath(b, p); g.SmoothingMode = SmoothingMode.Default;
        }
    }

    // the small version on the Overview: the drive in use and the one after it
    class DriveMini : Control
    {
        List<DriveFact> list = new List<DriveFact>(); string shown = ""; public DriveMini() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true); TabStop = false; AccessibleRole = AccessibleRole.StaticText; }
        public void Display(List<DriveFact> l, int most) { var a = l.GetRange(0, Math.Min(most, l.Count)); string s = ""; foreach (var f in a) s += f.Letter + " " + Care.Size(f.Free) + " free" + (f.Low ? ", low" : "") + ". "; if (s == shown) return; shown = AccessibleName = s; list = a; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent.BackColor); float k = g.DpiX / 96; int row = (int)(26 * k), y = 0; using (var b = Look.Bold(9.5f)) using (var n = new Font("Segoe UI", 9.5f))
                foreach (var f in list) { const TextFormatFlags T = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter; TextRenderer.DrawText(g, f.Letter, b, new Rectangle(0, y, (int)(30 * k), row), Look.Ink, T); DriveRow.Meter(g, new Rectangle((int)(32 * k), y + row / 2 - (int)(3 * k), (int)(132 * k), (int)(8 * k)), f); TextRenderer.DrawText(g, Care.Size(f.Free) + " free" + (f.Low ? ", low" : ""), f.Low ? b : n, new Rectangle((int)(174 * k), y, Width - (int)(174 * k), row), f.Low ? Look.C(0x8A4A08) : Look.Soft, T); y += row; }
        }
    }
}

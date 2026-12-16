// DS Viewer Sync Setup: adds the companion program to a PC that already has DS Viewer. Also updates and removes it.
// Needs no administrator rights. Patient data is never touched: it stays in its own folder, also after removing the program.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("DS Viewer Sync Setup")]
[assembly: AssemblyProduct("DS Viewer Sync")]
[assembly: AssemblyVersion("1.3.0.0")]

static class Setup
{
    const string App = "DS Viewer Sync", Version = "1.3.0", Exe = "DS Viewer Sync.exe", Own = "DS Viewer Sync Setup.exe";
    static string dsv, links, startup, uninstallKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\DS Viewer Sync", quit = "DSViewerSync-quit-7781"; static string run = ""; static bool quiet, start = true, remove; [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, IntPtr a, IntPtr b);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WritePrivateProfileString(string s, string k, string v, string f);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPrivateProfileString(string s, string k, string d, StringBuilder r, int n, string f);
    static string Ini(string k) { var b = new StringBuilder(200); GetPrivateProfileString("Database", k, "", b, 200, IniFile); return b.ToString(); }
    static string IniFile { get { return Path.Combine(dsv, "Profiles\\handy.ini"); } }
    static string Target { get { return Path.Combine(dsv, "Sync"); } }

    static bool IsViewer(string f) { return !string.IsNullOrEmpty(f) && File.Exists(Path.Combine(f, "DS Viewer.exe")) && File.Exists(Path.Combine(f, "Profiles\\handy.ini")); }
    static string Find()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(uninstallKey)) if (k != null) { var v = k.GetValue("DSViewer") as string; if (IsViewer(v)) return v; }
        foreach (var d in DriveInfo.GetDrives()) try { if (d.DriveType == DriveType.Fixed && d.IsReady && IsViewer(d.Name + "DS Viewer")) return d.Name + "DS Viewer"; } catch (IOException) { } return null;
    }
    static bool Running(string name) { var l = Process.GetProcessesByName(name); foreach (var p in l) p.Dispose(); return l.Length > 0; }
    static bool Free(string file) { if (!File.Exists(file)) return true; try { using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return true; } catch (IOException) { return false; } }
    static void StopApp()
    {
        string f = Path.Combine(Target, Exe); if (Free(f)) return; EventWaitHandle e; if (EventWaitHandle.TryOpenExisting(quit, out e)) using (e) e.Set(); for (int i = 0; i < 120 && !Free(f); i++) Thread.Sleep(250);
        if (!Free(f)) throw new IOException(App + " is still running. Right-click its round icon next to the clock, choose Quit, and try again.");
    }
    static void NeedViewerClosed() { if (Running("DS Viewer") || Running("DSViewerImage")) throw new InvalidOperationException("Close DS Viewer first."); }
    static void Link(string file, string target, string args) { Directory.CreateDirectory(Path.GetDirectoryName(file)); dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic s = sh.CreateShortcut(file); s.TargetPath = target; s.Arguments = args; s.WorkingDirectory = Path.GetDirectoryName(target); s.Save(); }

    static void Install()
    {
        NeedViewerClosed(); StopApp(); Directory.CreateDirectory(Target); string f = Path.Combine(Target, Exe), t = f + ".new";
        using (var a = Assembly.GetExecutingAssembly().GetManifestResourceStream("app")) using (var b = File.Create(t)) { a.CopyTo(b); b.Flush(true); } if (File.Exists(f)) File.Replace(t, f, null); else File.Move(t, f);   // the old program stays whole until the new one is complete
        string me = Application.ExecutablePath, own = Path.Combine(Target, Own); if (!string.Equals(me, own, StringComparison.OrdinalIgnoreCase)) File.Copy(me, own, true);
        Link(Path.Combine(links, App + ".lnk"), f, "");
        using (var k = Registry.CurrentUser.CreateSubKey(uninstallKey)) { k.SetValue("DisplayName", App); k.SetValue("DisplayVersion", Version); k.SetValue("DisplayIcon", f); k.SetValue("InstallLocation", Target); k.SetValue("DSViewer", dsv); k.SetValue("UninstallString", "\"" + own + "\" /uninstall"); k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1); k.SetValue("EstimatedSize", (int)((new FileInfo(f).Length + new FileInfo(own).Length) / 1024)); }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); Begin();   // Windows shows the new icon
    }
    static void Begin() { if (start) Process.Start(new ProcessStartInfo(Path.Combine(Target, Exe), run) { WorkingDirectory = Target }); }
    // an update that fails must not leave DS Viewer without the program it depends on
    static int Update()
    {
        bool was = !Free(Path.Combine(Target, Exe)); try { Install(); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.Message); if (was && File.Exists(Path.Combine(Target, Exe)) && Free(Path.Combine(Target, Exe))) Begin(); return 1; }
    }
    static bool UsesSync { get { return File.Exists(IniFile) && Ini("Remote") == "1" && Ini("ServerIP") == "127.0.0.1"; } }
    static void Uninstall()
    {
        NeedViewerClosed(); StopApp(); if (UsesSync && !WritePrivateProfileString("Database", "Remote", "0", IniFile)) throw new IOException("DS Viewer's settings could not be changed. Nothing was removed.");
        foreach (var l in new[] { Path.Combine(links, App + ".lnk"), Path.Combine(startup, App + ".lnk") }) if (File.Exists(l)) File.Delete(l);
        string f = Path.Combine(Target, Exe); if (File.Exists(f)) File.Delete(f); Registry.CurrentUser.DeleteSubKeyTree(uninstallKey, false);
        try { string sp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App, "server"); if (links == Environment.GetFolderPath(Environment.SpecialFolder.Programs) && Directory.Exists(sp)) Directory.Delete(sp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }   // the server program only; the server data stays
        // this program cannot delete itself while it runs; only its own file goes, and the folder only when it is empty
        string own = Path.Combine(Target, Own); Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 4 127.0.0.1 >nul & del \"" + own + "\" & rmdir \"" + Target + "\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
    }

    static void Label(Form f, string t, int y, int h, bool big = false) { var l = new Label { Text = t }; l.SetBounds(24, y, 472, h); if (big) l.Font = new Font("Segoe UI Semibold", 15f); f.Controls.Add(l); }
    static int Window()
    {
        int code = 1; using (var f = new Form { Text = App + " Setup " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3), Font = new Font("Segoe UI", 10f), ClientSize = new Size(520, 300), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, StartPosition = FormStartPosition.CenterScreen, BackColor = Color.White, Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) })
        {
            bool update = File.Exists(Path.Combine(Target, Exe)); var box = new TextBox { Text = dsv ?? "" }; var pick = new Button { Text = "Browse...", FlatStyle = FlatStyle.System }; var go = new Button { Text = remove ? "Remove" : update ? "Update" : "Install", FlatStyle = FlatStyle.System }; var no = new Button { Text = "Cancel", FlatStyle = FlatStyle.System }; var note = new Label { ForeColor = Color.Firebrick };
            Label(f, remove ? "Remove " + App : (update ? "Update " : "Install ") + App, 18, 34, true);
            Label(f, remove ? (UsesSync ? "DS Viewer will go back to its own old database. Patients and X-rays added since you switched to sync are not in it.\n\nThey are NOT deleted: the synced database stays on this PC (and on the server), and is used again if you install this program again." : "The synced database stays on this PC. Only the program is removed.") : "Adds offline work and sync between your PCs to DS Viewer. Nothing changes in DS Viewer until you choose to switch it over in the window that opens afterwards.", 60, remove ? 130 : 66);
            if (!remove) { Label(f, "DS Viewer folder", 134, 22); box.SetBounds(24, 158, 368, 28); pick.SetBounds(400, 156, 96, 32); f.Controls.Add(box); f.Controls.Add(pick); } note.SetBounds(24, 198, 472, 44); f.Controls.Add(note); go.SetBounds(288, 252, 100, 34); no.SetBounds(396, 252, 100, 34); f.Controls.Add(go); f.Controls.Add(no); f.CancelButton = no;
            pick.Click += (o, e) => { using (var b = new FolderBrowserDialog { Description = "Choose the folder of DS Viewer" }) if (b.ShowDialog(f) == DialogResult.OK) box.Text = b.SelectedPath; }; no.Click += (o, e) => f.Close();
            go.Click += (o, e) => { if (!remove) { string d = box.Text.Trim().TrimEnd('\\'); if (!IsViewer(d)) { note.Text = "DS Viewer was not found in that folder."; return; } dsv = d; } go.Enabled = false; note.Text = ""; f.Refresh(); try { if (remove) Uninstall(); else Install(); code = 0; f.Close(); } catch (Exception x) { note.Text = x.Message; go.Enabled = true; } };
            f.ShowDialog();
        }
        if (code == 0 && remove) MessageBox.Show(App + " was removed. The synced database was kept.", App); return code;
    }

    [STAThread]
    static int Main(string[] a)
    {
        links = Environment.GetFolderPath(Environment.SpecialFolder.Programs); startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "/uninstall") remove = true; else if (a[i] == "/quiet") quiet = true; else if (a[i] == "/nostart") start = false; else if (i + 1 < a.Length && a[i] == "/dsv") dsv = a[++i];
            // for tests only: other places for the shortcuts and the entry in Windows
            else if (i + 1 < a.Length && a[i] == "/run") run = Encoding.UTF8.GetString(Convert.FromBase64String(a[++i]));   // how the program was started before an update
            else if (i + 1 < a.Length && a[i] == "/links") links = startup = a[++i]; else if (i + 1 < a.Length && a[i] == "/key") uninstallKey = a[++i]; else if (i + 1 < a.Length && a[i] == "/port") quit = "DSViewerSync-quit-" + int.Parse(a[++i]);
        }
        Application.EnableVisualStyles(); dsv = dsv ?? Find(); if (dsv != null) dsv = dsv.TrimEnd('\\'); if (remove && dsv == null) dsv = Path.GetDirectoryName(Path.GetDirectoryName(Application.ExecutablePath));
        if (!quiet) { if (dsv == null) dsv = "C:\\DS Viewer"; return Window(); }
        try { if (!remove && !IsViewer(dsv)) throw new IOException("DS Viewer was not found."); if (!remove) return Update(); Uninstall(); return 0; } catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}

// DS Viewer Sync: the program that runs next to the clock. Hosts the local database for DS Viewer and keeps it in step with the server.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("DS Viewer Sync")]
[assembly: System.Reflection.AssemblyProduct("DS Viewer Sync")]
[assembly: System.Reflection.AssemblyVersion("1.4.0.0")]

namespace DsvCompanion
{
    static class Ini
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WritePrivateProfileString(string s, string k, string v, string f);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPrivateProfileString(string s, string k, string d, StringBuilder r, int n, string f);
        public static string Get(string f, string s, string k) { var b = new StringBuilder(500); GetPrivateProfileString(s, k, "", b, 500, f); return b.ToString(); }
        public static void Set(string f, string s, string k, string v) { if (!WritePrivateProfileString(s, k, v, f)) throw new IOException("Cannot change " + f + " (Windows error " + Marshal.GetLastWin32Error() + ")"); }
    }

    class TrayForm : Form
    {
        const string AppName = "DS Viewer Sync";
        readonly Store st; readonly DsServer srv; readonly Care care; readonly string home; string working; DateTime lowTold = DateTime.MinValue; SyncClient sync; readonly NotifyIcon tray = new NotifyIcon(); readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1500 };
        readonly string root, logFile; readonly int port; bool quitting, pendingRefresh, newcomer; long knownTo; DateTime refreshedAt = DateTime.MinValue; bool told, held; readonly object gate = new object();
        readonly TextBox folder = new TextBox(), address = new TextBox(), code = new TextBox(), logBox = new TextBox();
        readonly Label big = new Label(), counts = new Label(), mode = new Label(); readonly FlatBtn import = new FlatBtn(), useSync = new FlatBtn(), useOwn = new FlatBtn(), link = new FlatBtn(), refresh = new FlatBtn(); readonly CheckBox startup = new CheckBox(), always = new CheckBox();
        readonly FlatBtn copyOnly = new FlatBtn(), page = new FlatBtn(), far = new FlatBtn(), restore = new FlatBtn(), archive = new FlatBtn(), test = new FlatBtn(), relink = new FlatBtn(), keep = new FlatBtn(), upNow = new FlatBtn(), upLook = new FlatBtn(), upBack = new FlatBtn(); readonly Label space = new Label(), decide = new Label();

        public TrayForm(string homeFolder, int basePort, string dsv)
        {
            home = homeFolder; root = DataPlace.Resolve(home); port = basePort; Directory.CreateDirectory(root); logFile = Path.Combine(root, "log.txt"); st = new Store(root, Log); srv = new DsServer(st, port, Log, false); srv.Start(); Log("Started"); care = new Care(st, Log); Action now = () => { var c = sync; if (c != null) c.Now(); }; care.FoundDamage += now; srv.FoundDamage += now; care.Start();
            Build(); folder.Text = dsv ?? st.Meta("dsv") ?? Guess(); address.Text = st.Meta("address") ?? ""; always.Checked = st.Meta("always") == "1"; startup.Checked = File.Exists(Shortcut()); Wire(); StartUpdates(); Connect(); if (Serving) StartServer(); choosing = true; (Serving ? asServer : asLink).Checked = true; choosing = false; Tick();
        }
        readonly RadioButton asLink = new RadioButton(), asServer = new RadioButton(); Card serveCard; readonly Label serveText = new Label(), serveAt = new Label(), serveData = new Label(), serveWall = new Label(), serveAtHead = new Label(), serveDataHead = new Label(), serveWallHead = new Label(), serveHint = new Label(); readonly FlatBtn serveGo = new FlatBtn(), serveAdd = new FlatBtn(), serveAllow = new FlatBtn(); HubHost host; bool choosing; volatile int wall = -1;
        readonly Band linkBand = new Band(540), upBand = new Band(396); readonly Label linkWhere = new Label(), linkState = new Label(), linkSync = new Label(), upNews = new Label(), upVersion = new Label(), upLooked = new Label(), upShort = new Label(); Card linkForm, linkDone; readonly CheckBox upAuto = new CheckBox();
        readonly DriveWatch drives = new DriveWatch(); readonly Panel driveList = new Panel { AutoScroll = true }; readonly DriveMini mini = new DriveMini(); readonly List<DriveRow> rows = new List<DriveRow>(); Updater up;
        static readonly Version Current = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version; static Icon own; static Icon Own { get { if (own == null) using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("icon")) own = new Icon(s); return own; } }
        static string Guess() { foreach (var p in new[] { Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")), "C:\\DS Viewer" }) if (File.Exists(Path.Combine(p, "Data\\HData.db"))) return p; return "C:\\DS Viewer"; }
        string IniFile { get { return Path.Combine(folder.Text.Trim(), "Profiles\\handy.ini"); } }

        // ---- the window: a menu on the left, one page at a time on the right
        readonly Panel[] pages = new Panel[7]; readonly FlatBtn[] menu = new FlatBtn[7]; readonly Card hero = new Card(); readonly Sign sign = new Sign(); readonly Label busy = new Label(), archived = new Label(); readonly Bar going = new Bar { Visible = false }, job = new Bar { Visible = false }; int phase; long goal;
        readonly Label[] tops = { new Label(), new Label(), new Label(), new Label() }, texts = { new Label(), new Label(), new Label(), new Label() }; readonly FlatBtn[] doors = { new FlatBtn(), new FlatBtn(), new FlatBtn(), new FlatBtn() };
        void Build()
        {
            Text = AppName; Font = new Font("Segoe UI", 10f); ClientSize = new Size(920, 564); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen; BackColor = Look.Ground; ForeColor = Look.Ink; tray.Icon = Dot(Color.Gray); Icon = Own;
            var side = new Panel { BackColor = Color.White }; Put(this, side, 0, 0, 211, 564); Put(this, new Panel { BackColor = Look.Line }, 211, 0, 1, 564); Put(side, new Label { Text = AppName, Font = Look.Bold(12.5f) }, 22, 20, 186, 30);
            string[] names = { "Overview", "DS Viewer", "Server", "Storage", "Archive", "Activity", "Updates" }, icons = { Look.Home, Look.Screen, Look.Cloud, Look.Disk, Look.Box, Look.List, Look.Down };
            for (int i = 0; i < 7; i++) { int n = i; menu[i] = new FlatBtn { Nav = true, Text = names[i], Icon = icons[i], Font = new Font("Segoe UI", 11f) }; Put(side, menu[i], 12, i == 6 ? 492 : 66 + i * 46, 187, i == 6 ? 36 : 42); menu[i].Click += (o, e) => Go(n); pages[i] = new Panel { BackColor = Look.Ground, Visible = false }; Put(this, pages[i], 212, 0, 708, 530); if (i > 0) Put(pages[i], new Label { Text = names[i], Font = Look.Bold(17f) }, 24, 18, 640, 38); }
            Put(side, new Panel { BackColor = Look.Line }, 12, 482, 187, 1); menu[6].Text = "Version " + Current.ToString(3); menu[6].Font = new Font("Segoe UI", 10f); upShort.Font = new Font("Segoe UI", 9f); upShort.ForeColor = Look.Soft; Put(side, upShort, 50, 528, 148, 20);
            Put(this, busy, 238, 530, 656, 20); Put(this, job, 238, 552, 656, 6); busy.ForeColor = Look.Main; busy.Font = Look.Bold(10f);

            // 0. overview
            var v = pages[0]; hero.Edge = Color.Empty; hero.Corner = 13; Put(v, hero, 26, 24, 656, 92); Put(hero, sign, 22, 22, 48, 48); big.Font = Look.Bold(17f); big.AutoEllipsis = counts.AutoEllipsis = true; Put(hero, big, 86, 16, 392, 34); Put(hero, counts, 88, 48, 390, 22); Put(hero, going, 88, 74, 384, 7); going.Fill = Look.C(0x256AA8); going.Rest = Look.C(0xBDD3E8); refresh.Text = "Refresh DS Viewer"; refresh.Primary = true; refresh.Font = Look.Bold(10f); Put(hero, refresh, 490, 27, 146, 38);
            string[] heads = { "DS Viewer", "Server", "Storage", "Archive" }, signs = { Look.Screen, Look.Cloud, Look.Disk, Look.Box }, go = { "Change", "Open PC Sync page", "All drives", "Archive patients" };
            for (int i = 0; i < 4; i++)
            {
                var c = new Card(); Put(v, c, 26 + i % 2 * 336, 134 + i / 2 * 196, 320, 180); Put(c, new Label { Text = signs[i], Font = Look.Icons(11f), ForeColor = Look.Soft, UseMnemonic = false }, 16, 17, 24, 22); Put(c, new Label { Text = heads[i], ForeColor = Look.Soft }, 42, 15, 260, 22);
                tops[i].Font = Look.Bold(13f); tops[i].AutoEllipsis = true; Put(c, tops[i], 15, 40, 292, 28); texts[i].ForeColor = Look.Soft; texts[i].AutoEllipsis = true; Put(c, texts[i], 16, 70, 292, 58); doors[i].Text = go[i]; doors[i].Font = Look.Bold(9.5f); Put(c, doors[i], 16, 132, i == 1 ? 154 : i == 3 ? 132 : 94, 34); if (i == 2) { Put(c, mini, 16, 70, 292, 54); texts[i].Visible = false; }
            }
            doors[0].Click += (o, e) => Go(1); doors[1].Click += (o, e) => { if (sync == null || host != null && (wall == 0 || host.State != HubHost.Running)) Go(2); else OpenPage(); }; doors[2].Click += (o, e) => Go(3); doors[3].Click += (o, e) => OpenArchive();

            // 1. DS Viewer
            var a = Page(1, 66, 232); Put(a, new Label { Text = "DS Viewer folder" }, 20, 18, 300, 22); Field(a, folder, 20, 42, 616); mode.ForeColor = Look.Soft; Put(a, mode, 20, 92, 616, 62); import.Text = "Copy and switch over"; import.Primary = true; Put(a, import, 20, 174, 172, 38); copyOnly.Text = "Copy only"; Put(a, copyOnly, 202, 174, 94, 38); useSync.Text = "Switch only"; Put(a, useSync, 306, 174, 104, 38); useOwn.Text = "Back to its own database"; Put(a, useOwn, 420, 174, 190, 38);
            var s = Page(1, 314, 122); startup.Text = "Start with Windows"; Put(s, startup, 20, 14, 600, 26); Put(s, new Label { Text = "Needed: DS Viewer cannot open without this program.", ForeColor = Look.Soft }, 38, 40, 590, 22); always.Text = "Refresh DS Viewer by itself even while a study is open"; Put(s, always, 20, 76, 600, 26);
            // 2. server: link to one, or be one
            Put(pages[2], linkBand, 26, 66, 656, 92); var ch = Page(2, 170, 50); asLink.Text = "Link to a server"; asServer.Text = "This PC is the server"; Put(ch, asLink, 20, 12, 190, 26); Put(ch, asServer, 224, 12, 260, 26); var b = linkForm = Page(2, 232, 198);
            var sv = serveCard = Page(2, 232, 198); sv.Visible = false; serveText.UseMnemonic = false; Put(sv, serveText, 20, 16, 616, 118); var sh = new[] { serveAtHead, serveDataHead, serveWallHead }; string[] st3 = { "Address", "Server data", "Other PCs" }; var sl = new[] { serveAt, serveData, serveWall }; for (int i = 0; i < 3; i++) { sh[i].Text = st3[i]; sh[i].ForeColor = Look.Soft; Put(sv, sh[i], 20, 20 + i * 34, 110, 24); sl[i].AutoEllipsis = true; sl[i].UseMnemonic = false; Put(sv, sl[i], 134, 20 + i * 34, 502, 24); }
            serveHint.Text = "Set your router to always give this PC the same address."; serveHint.ForeColor = Look.Soft; Put(sv, serveHint, 134, 112, 502, 24); serveGo.Text = "Make this PC the server..."; serveGo.Primary = true; Put(sv, serveGo, 20, 142, 214, 38); serveAdd.Text = "Add a PC..."; serveAdd.Primary = true; Put(sv, serveAdd, 20, 142, 122, 38); serveAllow.Text = "Let other PCs connect..."; Put(sv, serveAllow, 152, 142, 200, 38); Put(b, new Label { Text = "Address" }, 20, 18, 220, 22); Field(b, address, 20, 42, 240); Put(b, new Label { Text = "for example 192.168.1.20", ForeColor = Look.Soft }, 274, 49, 300, 22); Put(b, new Label { Text = "Code" }, 20, 88, 220, 22); Field(b, code, 20, 112, 500); code.UseSystemPasswordChar = true; link.Text = "Link"; link.Primary = true; Put(b, link, 534, 111, 102, 38); Put(b, new Label { Text = "Make a code on the server, with Add a PC on its PC Sync page.", ForeColor = Look.Soft, UseMnemonic = false }, 20, 160, 500, 22); keep.Text = "Keep the old link"; Put(b, keep, 500, 156, 136, 32); keep.Visible = false;
            var n2 = linkDone = Page(2, 232, 198); n2.Visible = false; string[] what = { "Address", "Connection", "Sync" }; var says = new[] { linkWhere, linkState, linkSync }; for (int i = 0; i < 3; i++) { Put(n2, new Label { Text = what[i], ForeColor = Look.Soft }, 20, 20 + i * 34, 110, 24); says[i].AutoEllipsis = true; says[i].UseMnemonic = false; Put(n2, says[i], 134, 20 + i * 34, 502, 24); }
            test.Text = "Test the link"; Put(n2, test, 20, 142, 122, 38); relink.Text = "Link again with a new code..."; Put(n2, relink, 152, 142, 222, 38);
            var w = Page(2, 442, 76); Put(w, new Label { Text = "PC Sync page", Font = Look.Bold(11f) }, 20, 12, 400, 24); decide.AutoEllipsis = true; Put(w, decide, 20, 39, 440, 22); decide.ForeColor = Look.Soft; page.Text = "Open PC Sync page"; Put(w, page, 476, 19, 160, 38);
            // 3. storage
            Put(pages[3], driveList, 26, 62, 680, 336); var d = Page(3, 408, 108); Put(d, new Label { Text = "Backups", Font = Look.Bold(10.5f) }, 20, 12, 200, 22); space.ForeColor = Look.Soft; space.AutoEllipsis = true; Put(d, space, 20, 36, 360, 64); far.Text = "Backup place..."; Put(d, far, 400, 35, 128, 38); restore.Text = "Restore..."; Put(d, restore, 538, 35, 98, 38);
            // 4. archive
            var r = Page(4, 66, 220); archived.Font = Look.Bold(13f); Put(r, archived, 19, 16, 616, 30); Put(r, new Label { Text = "Patients without activity for 10 years or more can be moved to a file on a USB drive. They leave DS Viewer and free the space. Patients can be brought back from the file at any time.", ForeColor = Look.Soft }, 20, 52, 616, 66); Put(r, new Label { Text = "The file is not encrypted. Lock the drive away and keep a second copy.", ForeColor = Look.Soft }, 20, 122, 616, 24); archive.Text = "Open the archive..."; archive.Primary = true; Put(r, archive, 20, 162, 160, 38);
            var bl = Page(4, 300, 132); Put(bl, new Label { Text = "Clean up", Font = Look.Bold(10.5f) }, 20, 14, 400, 24); Put(bl, new Label { Text = "Clear patients who have no X-ray or photo, and merge records of one person whose name was typed differently.", ForeColor = Look.Soft }, 20, 38, 616, 34); var blank = new FlatBtn { Text = "Patients without images..." }; Put(bl, blank, 20, 80, 210, 38); var twice = new FlatBtn { Text = "Possible duplicates..." }; Put(bl, twice, 242, 80, 190, 38); twice.Click += (o, e) => { if (sync == null) { MessageBox.Show(this, "Link this PC to the server first. The server compares the names.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); return; } using (var w0 = new DoublesForm(st, sync, Log)) w0.ShowDialog(this); Tick(); }; blank.Click += (o, e) => { using (var w0 = new BlankForm(st, sync, Log)) w0.ShowDialog(this); Tick(); };
            // 5. activity
            var l = Page(5, 66, 446); logBox.Multiline = true; logBox.ReadOnly = true; logBox.ScrollBars = ScrollBars.Vertical; logBox.BackColor = Color.White; logBox.BorderStyle = BorderStyle.None; Put(l, logBox, 14, 14, 634, 418);

            // 6. updates
            Put(pages[6], upBand, 26, 66, 656, 92); upNow.Text = "Update now"; upNow.Primary = true; upNow.Font = Look.Bold(10f); Put(upBand, upNow, 506, 27, 130, 38); var u1 = Page(6, 172, 148); Put(u1, new Label { Text = "What is new", Font = Look.Bold(10.5f) }, 20, 14, 400, 24); upNews.ForeColor = Look.Soft; upNews.AutoEllipsis = true; upNews.UseMnemonic = false; Put(u1, upNews, 20, 42, 616, 96);
            var u2 = Page(6, 334, 84); upAuto.Text = "Install updates by itself when DS Viewer is closed"; Put(u2, upAuto, 20, 14, 600, 26); Put(u2, new Label { Text = "Never while X-rays are copied, moved or synced. A database backup is made first.", ForeColor = Look.Soft }, 38, 42, 590, 22);
            var u3 = Page(6, 432, 84); upVersion.Font = Look.Bold(10.5f); upVersion.Text = "This PC has version " + Current.ToString(3); Put(u3, upVersion, 20, 16, 330, 24); upLooked.ForeColor = Look.Soft; Put(u3, upLooked, 20, 42, 330, 22); upLook.Text = "Look now"; Put(u3, upLook, 360, 23, 96, 38); Put(u3, upBack, 466, 23, 170, 38); upBack.Visible = false;

            var m = new ContextMenuStrip(); m.Items.Add("Open", null, (o, e) => Open()); m.Items.Add("Refresh DS Viewer now", null, (o, e) => RefreshNow()); m.Items.Add("-"); m.Items.Add("Quit (DS Viewer will stop working)", null, (o, e) => { if (working != null) { Open(); return; } quitting = true; Close(); });
            tray.ContextMenuStrip = m; tray.Text = AppName; tray.Visible = true; Look.Fit(this); Go(0);
        }
        Card Page(int n, int y, int h) { var c = new Card(); Put(pages[n], c, 26, y, 656, h); return c; }
        void Go(int n)
        {
            for (int i = 0; i < 7; i++) { pages[i].Visible = i == n; menu[i].Picked = i == n; }
            if (n == 5) try { var all = File.ReadAllLines(logFile); int k = Math.Max(0, all.Length - 400); logBox.Text = string.Join("\r\n", all, k, all.Length - k) + "\r\n"; logBox.Select(logBox.TextLength, 0); logBox.ScrollToCaret(); } catch (IOException) { }
        }
        void OpenArchive() { using (var f = new ArchiveForm(st, sync, ArchivePlace, Log)) f.ShowDialog(this); Tick(); }
        // the colour of the bar at the top follows the state
        void Mood(Color c)
        {
            Color back, ink, dot; string i; if (c == Color.SeaGreen) { back = Look.C(0xDFF0EA); ink = Look.C(0x12382C); dot = Look.C(0x1B7A57); i = Look.Check; } else if (c == Color.DodgerBlue) { back = Look.C(0xE0ECF8); ink = Look.C(0x14344F); dot = Look.C(0x256AA8); i = Look.Arrows; } else if (c == Color.DarkOrange) { back = Look.C(0xFBECD9); ink = Look.C(0x4F2F07); dot = Look.C(0xAD5D0C); i = Look.Alert; } else { back = Look.C(0xE6ECEE); ink = Look.Ink; dot = Look.Soft; i = Look.Screen; }
            if (hero.BackColor == back && sign.Icon == i) return; hero.BackColor = back; big.ForeColor = counts.ForeColor = ink; sign.Fill = dot; sign.Icon = i; hero.Invalidate(true);
        }
        // an input with a soft round border
        static void Field(Control p, TextBox b, int x, int y, int w) { var c = new Card { Corner = 7, Edge = Look.Edge, Cursor = Cursors.IBeam }; Put(p, c, x, y, w, 36); b.BorderStyle = BorderStyle.None; b.ForeColor = Look.Ink; Put(c, b, 11, 9, w - 22, 20); c.Click += (o, e) => b.Focus(); b.Enter += (o, e) => { c.Edge = Look.Main; c.Invalidate(); }; b.Leave += (o, e) => { c.Edge = Look.Edge; c.Invalidate(); }; }
        // texts start a little to the right of their box, so labels are moved to line up with buttons
        internal static void Put(Control p, Control c, int x, int y, int w, int h) { if (c is Label && x > 2) x -= 3; c.SetBounds(x, y, w, h); p.Controls.Add(c); }
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        static Icon Dot(Color c) { using (var b = new Bitmap(32, 32)) { using (var g = Graphics.FromImage(b)) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; using (var w = new SolidBrush(Color.White)) g.FillEllipse(w, 1, 1, 30, 30); using (var s = new SolidBrush(c)) g.FillEllipse(s, 4, 4, 24, 24); } var h = b.GetHicon(); try { using (var i = Icon.FromHandle(h)) return (Icon)i.Clone(); } finally { DestroyIcon(h); } } }

        void Wire()
        {
            import.Click += (o, e) => Import(true); copyOnly.Click += (o, e) => Import(false); asServer.CheckedChanged += (o, e) => Choose(); serveGo.Click += (o, e) => BecomeServer(); serveAdd.Click += (o, e) => OpenPage(); serveAllow.Click += (o, e) => AllowOthers(); test.Click += (o, e) => TestLink(); relink.Click += (o, e) => { relinking = true; fail = null; Tick(); code.Focus(); }; keep.Click += (o, e) => { relinking = false; fail = null; code.Clear(); address.Text = st.Meta("address") ?? ""; Tick(); }; address.TextChanged += (o, e) => { if (asking == 0) fail = null; }; code.TextChanged += (o, e) => { if (asking == 0) fail = null; }; upNow.Click += (o, e) => InstallUpdate(); upLook.Click += (o, e) => { up.Now(); Tick(); }; upBack.Click += (o, e) => GoBack(); upAuto.CheckedChanged += (o, e) => st.Meta("autoupdate", upAuto.Checked ? "1" : "0"); far.Click += (o, e) => ChooseBackup(); restore.Click += (o, e) => RestoreData(); archive.Click += (o, e) => OpenArchive(); page.Click += (o, e) => OpenPage(); useSync.Click += (o, e) => Switch(true); useOwn.Click += (o, e) => Switch(false); link.Click += (o, e) => LinkNow(); refresh.Click += (o, e) => RefreshNow();
            startup.CheckedChanged += (o, e) => Guarded(() => SetStartup(startup.Checked)); always.CheckedChanged += (o, e) => st.Meta("always", always.Checked ? "1" : "0");
            tray.DoubleClick += (o, e) => Open(); tray.BalloonTipClicked += (o, e) => { if (pendingRefresh) RefreshNow(); else Open(); }; timer.Tick += (o, e) => Tick(); timer.Start();
            FormClosing += (o, e) => { if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; } tray.Visible = false; if (!stopped) { timer.Stop(); if (sync != null) sync.Stop(); srv.Stop(); care.Stop(); } if (host != null) host.Stop(); if (up != null) up.Stop(); Log("Stopped"); };
        }
        void Open() { opening = true; Show(); WindowState = FormWindowState.Normal; opening = false; Activate(); Tick(); }
        // the minimize button puts the window next to the clock, unless a question or another window of this program is open
        bool opening; [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (!opening && Visible && WindowState == FormWindowState.Minimized && IsWindowEnabled(Handle)) Hide(); }
        void Guarded(Action a) { try { a(); } catch (Exception e) { Log(e.Message); MessageBox.Show(this, e.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); } }
        void Log(string t)
        {
            string l = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss  ") + t; lock (gate) { try { if (File.Exists(logFile) && new FileInfo(logFile).Length > 2000000) { File.Delete(logFile + ".old"); File.Move(logFile, logFile + ".old"); } File.AppendAllText(logFile, l + "\r\n"); } catch (IOException) { } }
            if (logBox.IsHandleCreated) try { logBox.BeginInvoke((Action)(() => { if (logBox.TextLength > 40000) logBox.Clear(); logBox.AppendText(l + "\r\n"); })); } catch (InvalidOperationException) { }
        }

        // ---- 1. DS Viewer
        static bool ViewerRunning() { bool r = false; foreach (var n in new[] { "DS Viewer", "DSViewerImage" }) foreach (var p in Process.GetProcessesByName(n)) { r = true; p.Dispose(); } return r; }
        // Copies DS Viewer's own database, compares everything with the original, and (if asked) switches DS Viewer over only when all of it is right.
        void Import(bool thenSwitch)
        {
            string f = folder.Text.Trim(), db = Path.Combine(f, "Data\\HData.db"), stop = null; long need = 0, t;
            try { if (!File.Exists(db)) stop = "No DS Viewer database was found in that folder."; else if (ViewerRunning()) stop = "Close DS Viewer first."; else { if (st.Count("Image") == 0) need = Care.SizeOf(Path.Combine(f, "Images")) + (1L << 30); long free = Care.FreeOn(root, out t); if (free < need) stop = "Not enough space on this drive: " + Care.Size(need) + " is needed, " + Care.Size(free) + " is free. Use \"Move database\" first."; } } catch (Exception e) { stop = e.Message; }
            if (stop != null) { Guarded(() => { throw new IOException(stop); }); return; }
            if (thenSwitch) st.Meta("dsv", f); working = "Copying patients and images..."; Log(working); Tick();
            new Thread(() =>
            {
                Store.ImportReport r = null; string err = null;
                try { for (int round = 0; ; round++) { string before = Print(db); r = st.ImportChecked(f, (i, all) => { working = "Copying and checking image " + i + " of " + all + "..."; }); if (Print(db) == before) break; if (round == 2) throw new IOException("The old database keeps changing. Close DS Viewer and try again."); } st.Backup(true); care.Measure(); }
                catch (Exception e) { err = e.Message; }
                BeginInvoke((Action)(() => Imported(r, err, thenSwitch)));
            }) { IsBackground = true }.Start();
        }
        static string Print(string db) { string s = ""; foreach (var x in new[] { "", "-wal", "-journal" }) { var i = new FileInfo(db + x); s += i.Exists ? i.Length + "." + i.LastWriteTimeUtc.Ticks + "|" : "|"; } return s; }
        void Imported(Store.ImportReport r, string err, bool thenSwitch)
        {
            working = null; Tick(); if (err != null) { Guarded(() => { throw new IOException("Copying stopped: " + err + " Nothing was switched. It is safe to try again."); }); return; }
            string sum = r.Patients + " patients, " + r.Studies + " studies and " + r.Images + " images checked, " + r.NewImages + " newly copied"; Log(sum + ". The originals were not changed.");
            if (!r.Complete) { MessageBox.Show(this, r.Wrong.Count + " item(s) could not be copied correctly, so DS Viewer was not switched. It keeps using its own database.\n\n" + string.Join("\n", r.Wrong.GetRange(0, Math.Min(5, r.Wrong.Count))) + "\n\nThe log below lists them all.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            string note = (r.Missing.Count > 0 ? r.Missing.Count + " image(s) have no file in the old database, so they could not be copied.\n" : "") + (r.Suspect.Count > 0 ? r.Suspect.Count + " picture(s) were probably already damaged in the old database. They were copied as they are.\n" : "");
            if (!thenSwitch) { MessageBox.Show(this, sum + ".\n\n" + note + "DS Viewer was not switched.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (note != "" && MessageBox.Show(this, sum + ".\n\n" + note + "\nThe log lists them. Everything else is correct. Switch DS Viewer over now?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (Switch(true)) MessageBox.Show(this, sum + ".\n\nDS Viewer now uses the synced database. You can open it.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        // on = use the synced database. Returns whether DS Viewer's settings now say so.
        bool Switch(bool on)
        {
            bool done = false; Guarded(() =>
            {
                string f = IniFile; if (!File.Exists(f)) throw new IOException("DS Viewer's settings were not found in that folder."); if (ViewerRunning()) throw new InvalidOperationException("Close DS Viewer first.");
                if (!on && MessageBox.Show(this, "DS Viewer will show its own old database again. Patients and X-rays added since you switched to sync are NOT in it. They stay safe here and on the server.\n\nSwitch back?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (!File.Exists(f + ".before-sync")) File.Copy(f, f + ".before-sync"); st.Meta("dsv", folder.Text.Trim());
                if (on) { Ini.Set(f, "Database", "ServerbyIP", "1"); Ini.Set(f, "Database", "ServerIP", "127.0.0.1"); Ini.Set(f, "Database", "ServerPort", port.ToString()); }
                Ini.Set(f, "Database", "Remote", on ? "1" : "0"); if (on && !startup.Checked) startup.Checked = true; if (Ini.Get(f, "Database", "Remote") != (on ? "1" : "0")) throw new IOException("DS Viewer's settings could not be changed."); Log(on ? "DS Viewer now uses the synced database" : "DS Viewer uses its own database again"); done = true;
            }); Tick(); return done;
        }
        static string Shortcut() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), AppName + ".lnk"); }
        void SetStartup(bool on)
        {
            string l = Shortcut(); if (!on) { if (File.Exists(l)) File.Delete(l); return; } if (File.Exists(l)) return;
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic s = sh.CreateShortcut(l); s.TargetPath = Application.ExecutablePath; s.Arguments = "--tray"; s.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory; s.Save();
        }

        // ---- 2. server. The code is kept encrypted for this Windows user.
        // A new code is tried first. Only when the server accepts it does it take the place of the old one.
        int asking; bool relinking; string[] fail; int failMood; string tested = "";
        void LinkNow()
        {
            string a = address.Text.Trim(); HubLink h; try { h = HubLink.Parse(a, code.Text); } catch (FormatException e) { Fail(Band.Bad, "Check what you typed", e.Message); return; }
            asking = 1; fail = null; Log("Asking the server at " + h.Host + " to accept this PC"); Tick(); var c = new SyncClient(st, h, Log);
            new Thread(() =>
            {
                string name, why; int f = c.Hello(out name, out why); try { BeginInvoke((Action)(() =>
                {
                    asking = 0; if (f != 0) { Log("Not linked: " + why); if (f == 1) Fail(Band.Bad, "The server refused this code", "Copy the whole code, or make a new one under PC Sync > Add a PC."); else if (f == 2) Fail(Band.Bad, "This code is not from that server", "The code and the address do not belong together. Make a new code under PC Sync > Add a PC."); else if (f == 3) Fail(Band.Care, "No answer from " + h.Host, "Check the address, and that the server is switched on."); else Fail(Band.Care, "The link did not work", why); return; }
                    Guarded(() => { st.Meta("address", a); st.Meta("code", Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(h.Secret), null, DataProtectionScope.CurrentUser))); st.Meta("linkName", name); st.Meta("serverPc", c.ServerIsPc ? "1" : "0"); st.Meta("linkedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)); relinking = false; tested = ""; code.Clear(); Log("The server accepted this PC as " + name); Connect(); }); Tick();
                })); } catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }
        void Fail(int mood, string head, string text) { failMood = mood; fail = new[] { head, text }; Tick(); }
        void TestLink()
        {
            var c = sync; if (c == null) return; asking = 2; Tick(); new Thread(() => { string name, why; int f = c.Hello(out name, out why); try { BeginInvoke((Action)(() => { asking = 0; tested = f == 0 ? "Tested at " + DateTime.Now.ToString("HH:mm:ss") + ", the server answered" : "Tested at " + DateTime.Now.ToString("HH:mm:ss") + ". " + why; if (f == 0) { c.Name = name; st.Meta("linkName", name); } Log("Link test: " + (f == 0 ? "the server knows this PC as " + name : why)); c.Now(); Tick(); })); } catch (InvalidOperationException) { } }) { IsBackground = true }.Start();
        }
        string LinkName { get { string n = sync == null ? null : sync.Name; return string.IsNullOrEmpty(n) ? st.Meta("linkName") ?? "" : n; } }
        // ---- this PC as the server
        bool Serving { get { return st.Meta("server") == "1"; } }
        void StartServer() { string d = st.Meta("serverData"); host = new HubHost(d, () => st.Meta("serverMade") == d, Log); host.Start(); HubHost.Awake(true); wall = -1; new Thread(() => { try { wall = HubHost.Allowed() ? 1 : 0; } catch (Exception) { wall = 0; } }) { IsBackground = true }.Start(); }
        void Choose()
        {
            if (choosing) return; if (Serving && asLink.Checked) { LeaveServer(); choosing = true; (Serving ? asServer : asLink).Checked = true; choosing = false; } fail = null; Tick();
        }
        void BecomeServer()
        {
            long need = Care.SizeOf(Path.Combine(root, "files")) + (2L << 30); bool x = false; string d = AskFolder("Server data", "Choose a drive for the server's own copy of everything. It needs " + Care.Size(need) + " free. Patients and X-rays on this PC stay where they are.", "Continue", Path.Combine(Path.GetPathRoot(root), AppServer), AppServer, false, ref x); if (string.IsNullOrEmpty(d)) return;
            string p = null; try { long t; string a = Path.GetFullPath(d).TrimEnd('\\') + "\\", b = root.TrimEnd('\\') + "\\"; bool again = File.Exists(Path.Combine(d, "sync", "sync.db")); if (!Path.IsPathRooted(d) || d.StartsWith("\\\\") || new DriveInfo(Path.GetPathRoot(d)).DriveType == DriveType.Network) p = "Choose a folder on a drive inside this PC."; else if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase)) p = "Choose a folder outside the database folder."; else if (!again && Care.FreeOn(d, out t) < need) p = "Not enough space there: " + Care.Size(need) + " is needed."; } catch (Exception e) { p = e.Message; } if (p != null) { Guarded(() => { throw new IOException(p); }); return; }
            if (MessageBox.Show(this, "Make this PC the server?\n\n\u2022  The other PCs sync only while this PC is on and you are signed in. They keep working without it.\n\u2022  This PC will not go to sleep by itself.\n" + (HubHost.HasNode ? "" : "\u2022  A part of 83 MB is fetched from nodejs.org now.\n") + (sync != null ? "\u2022  This PC leaves the server it is linked to now. Nothing is deleted there. Link every other PC to this one too, or they will not be in step.\n" : "") + "\nWindows then asks whether other PCs on your network may connect.", AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            bool open; try { open = HubHost.Allowed() || HubHost.Allow(); } catch (Exception) { open = false; } if (!open) Log("Windows Firewall was not changed: other PCs cannot connect yet"); Guarded(() => { st.Meta("serverData", d); if (File.Exists(Path.Combine(d, "sync", "sync.db"))) st.Meta("serverMade", d); st.Meta("selfLinked", ""); st.Meta("server", "1"); Log("Making this PC the server, with its data in " + d); StartServer(); }); Tick();
        }
        const string AppServer = "DS Viewer Server Data";
        void LeaveServer()
        {
            if (working != null || MessageBox.Show(this, "Stop being the server?\n\nThe other PCs keep working but are no longer in step, until each is linked to another server. The server data stays in\n" + st.Meta("serverData"), AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Guarded(() => { if (sync != null) sync.Stop(); sync = null; if (host != null) host.Stop(); host = null; HubHost.Awake(false); st.Meta("server", "0"); foreach (var k in new[] { "address", "code", "linkName", "linkedAt", "selfLinked", "serverPc" }) st.Meta(k, ""); address.Text = ""; Log("This PC is not the server any more"); });
        }
        void AllowOthers() { bool ok = false; Guarded(() => ok = HubHost.Allow()); wall = ok ? 1 : 0; if (ok) Log("Other PCs on this network may connect"); Tick(); }
        // the server PC is also a practice PC: it links to itself once its server runs. The old link is only replaced then.
        bool selfLinking; DateTime selfTried = DateTime.MinValue;
        void WatchServer()
        {
            var h = host; if (h == null || h.State != HubHost.Running) return; if (st.Meta("serverMade") != h.Data) st.Meta("serverMade", h.Data); if (selfLinking || (DateTime.Now - selfTried).TotalSeconds < 20 || st.Meta("selfLinked") == "1" && (sync == null || sync.Fault != 1 && sync.Fault != 2)) return; selfLinking = true; selfTried = DateTime.Now;
            new Thread(() =>
            {
                string c = null, why = ""; try { c = h.AddPc(Environment.MachineName); } catch (Exception e) { why = e.Message; } try { BeginInvoke((Action)(() =>
                {
                    selfLinking = false; if (host != h) return; if (c == null) { Log("This PC could not link to its own server: " + why); return; }
                    Guarded(() => { st.Meta("address", "127.0.0.1:" + HubHost.SyncPort); st.Meta("code", Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(c), null, DataProtectionScope.CurrentUser))); st.Meta("linkName", Environment.MachineName); st.Meta("selfLinked", "1"); relinking = false; Connect(); }); Tick();
                })); } catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }
        string ServerAddress { get { string a = HubHost.Address; return (a == "" ? "no network" : a) + (HubHost.SyncPort == 7785 ? "" : ":" + HubHost.SyncPort); } }
        void ShowServer()
        {
            var h = host; bool on = Serving && h != null; serveText.Visible = serveGo.Visible = !on; foreach (var c in new Control[] { serveAt, serveData, serveWall, serveAtHead, serveDataHead, serveWallHead, serveHint, serveAdd }) c.Visible = on; serveAllow.Visible = on && wall == 0; serveGo.Enabled = working == null && asking == 0;
            if (!on) { linkBand.Display(Band.Grey, "This PC can be the server", "The other PCs then link to this one. No other server is needed.", Look.Screen); string t = "The server keeps all PCs in step: it holds a copy of every patient and X-ray and passes on what changes.\r\n\r\nChoose the PC that is always on. It keeps a second copy of the X-rays for the server, so it needs the space twice. This does not receive images from other imaging software."; if (serveText.Text != t) serveText.Text = t; return; }
            string at = ServerAddress; if (h.State == HubHost.Running) { if (wall == 0) linkBand.Display(Band.Care, "Other PCs cannot connect yet", "Windows Firewall keeps them out. Choose \u201CLet other PCs connect\u201D."); else linkBand.Display(Band.Good, "This PC is the server", "The other PCs link to " + at + ". Keep this PC on and signed in."); }
            else if (h.State == HubHost.Failed) linkBand.Display(Band.Bad, "The server is not running", h.Problem + " It is tried again by itself."); else linkBand.Display(Band.Busy, h.State == HubHost.Fetching ? "Fetching the server part, " + h.Percent + " %" : "Starting the server...", h.State == HubHost.Fetching ? "83 MB from nodejs.org, only this once." : "This takes a few seconds.");
            serveAt.Text = at + ", or " + Environment.MachineName; serveData.Text = h.Data; serveWall.Text = wall == 1 ? "Can connect from this local network" : wall == 0 ? "Blocked by Windows Firewall" : "Checking..."; serveAdd.Enabled = h.State == HubHost.Running;
        }
        void ShowLink(string state)
        {
            bool sv = asServer.Checked; serveCard.Visible = sv; if (sv) { linkForm.Visible = linkDone.Visible = false; ShowServer(); return; }
            bool form = sync == null || relinking; linkForm.Visible = form; linkDone.Visible = !form; keep.Visible = relinking && sync != null; address.Enabled = code.Enabled = asking == 0; link.Enabled = asking == 0 && working == null; keep.Enabled = test.Enabled = relink.Enabled = asking == 0; string n = LinkName, name = n == "" ? "Linked" : "Linked as \u201C" + n + "\u201D", at = st.Meta("linkedAt"); DateTime when;
            if (sync != null && sync.Name != null && sync.Name != st.Meta("linkName")) st.Meta("linkName", sync.Name); if (sync != null && sync.Name != null) st.Meta("serverPc", sync.ServerIsPc ? "1" : "0");
            if (asking > 0) linkBand.Display(Band.Busy, "Asking the server...", "This takes a few seconds."); else if (fail != null) linkBand.Display(failMood, fail[0], fail[1]);
            else if (sync == null) linkBand.Display(Band.Grey, "This PC is not linked yet", "Enter the address and the code below. You can keep working without a link."); else if (relinking) linkBand.Display(Band.Grey, "Enter the new code", "The old link keeps working until the server accepts the new code.");
            else if (sync.Fault == 1) linkBand.Display(Band.Bad, "The server does not know this PC any more", "Link it again with a new code. Your work is kept here."); else if (sync.Fault == 2) linkBand.Display(Band.Bad, "Another server answered, not yours", "Nothing is sent to it. If the server was installed again, link this PC with a new code.");
            else if (sync.Online) linkBand.Display(Band.Good, "The server accepted this PC", name + (DateTime.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out when) ? " on " + when.ToString("d MMMM yyyy") + " at " + when.ToString("HH:mm") : "")); else if (sync.Problem == "") linkBand.Display(Band.Busy, "Connecting to the server...", name); else linkBand.Display(Band.Care, "The server does not answer", name + ". You can keep working; changes are sent as soon as it is back.");
            if (form) return; linkWhere.Text = st.Meta("address") ?? ""; linkState.Text = tested != "" ? tested : sync.Online ? "Connected and encrypted" : sync.Problem == "" ? "Connecting..." : sync.Problem; linkSync.Text = state + (sync.LastSync == DateTime.MinValue ? "" : ", last exchange at " + sync.LastSync.ToString("HH:mm"));
        }
        void Connect()
        {
            if (sync != null) { sync.Stop(); sync = null; } string a = st.Meta("address"), c = st.Meta("code"); if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(c)) return;
            try { sync = new SyncClient(st, HubLink.Parse(a, Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(c), null, DataProtectionScope.CurrentUser))), Log); }
            catch (CryptographicException) { Log("The saved code belongs to another Windows user. Link this PC again."); return; }
            sync.Status = care.Status; sync.MayRelease = care.Far.Holds; knownTo = st.HighestPatient; sync.Changed += u => { try { BeginInvoke((Action)(() => News(u))); } catch (InvalidOperationException) { } }; sync.Start();
        }

        // ---- refreshing
        void News(HashSet<string> uids)
        {
            pendingRefresh = true; if (st.NewPatients(uids, ref knownTo)) newcomer = true; if (newcomer || srv.OpenStudy == 0 || told) return; var p = st.Row("patient", srv.OpenPatient); if (p == null || !uids.Contains((string)p["Uid"]) || Refresher.Look(srv) == Refresher.State.NotRunning || always.Checked) return;
            told = true; tray.ShowBalloonTip(15000, "New on another PC", "The patient you have open was changed. Click here to refresh DS Viewer.", ToolTipIcon.Info);
        }
        void RefreshNow() { if (Refresher.Refresh(srv)) { pendingRefresh = told = newcomer = held = false; refreshedAt = DateTime.UtcNow; Log("DS Viewer refreshed"); } else tray.ShowBalloonTip(5000, AppName, Refresher.Look(srv) == Refresher.State.NotRunning ? "DS Viewer is not open." : "DS Viewer is busy. Finish what is open there and try again.", ToolTipIcon.Info); }
        void Tick()
        {
            if (pendingRefresh) { var s = Refresher.Look(srv); if (s == Refresher.State.NotRunning) { pendingRefresh = told = newcomer = false; } else if (s == Refresher.State.Busy) { if (newcomer && !held) { held = true; Log("A new patient arrived; DS Viewer is refreshed when the work open there is done"); } } else if ((DateTime.UtcNow - refreshedAt).TotalSeconds > 15 && (always.Checked || Refresher.MayRefreshAlone(srv) || newcomer && Refresher.MayRefreshSoon(srv))) { if (Refresher.Refresh(srv)) { Log(newcomer ? "DS Viewer refreshed: a new patient arrived" : "DS Viewer refreshed"); pendingRefresh = told = newcomer = held = false; refreshedAt = DateTime.UtcNow; } } }
            long wait = st.Pending; int miss = sync == null ? 0 : sync.MissingCount; Color c; string t; if (sync != null && sync.Online && wait > 0) wait = Math.Max(1, wait - sync.Handed);
            // progress: how much is left of the most there was since this round of sending or fetching began
            int ph = wait > 0 ? 1 : miss > 0 ? 2 : 0; long left = ph == 1 ? wait : miss; if (ph != phase || left > goal) { goal = left; phase = ph; }
            bool moving = sync != null && sync.Online && ph > 0; going.Part = moving ? (double)(goal - left) / goal : 0; going.Visible = moving; string pct = moving ? (int)(100 * (goal - left) / goal) + " %" : "";
            if (sync == null) { c = Color.Gray; t = "Working on this PC only"; }
            else if (sync.Online) { c = wait + miss > 0 || !sync.Caught ? Color.DodgerBlue : Color.SeaGreen; t = wait > 0 ? "Sending " + wait + " change(s)" : miss > 0 ? "Fetching " + miss + " image(s)" : sync.Caught ? "Everything is in step" : "Checking for changes"; }
            else { c = Color.DarkOrange; t = wait > 0 ? "Offline. " + wait + " change(s) saved here" : "Offline. You can keep working"; }
            if (big.Text != t) { big.Text = t; var old = tray.Icon; tray.Icon = Dot(c); old.Dispose(); string tip = AppName + ": " + t + (moving ? ", " + pct : ""); tray.Text = tip.Length > 63 ? tip.Substring(0, 60) + "..." : tip; } Mood(c);
            long high = st.HighestId; counts.Text = high > 60000 ? "DS Viewer is close to its limit of 65 535 records!" : moving ? (goal - left) + " of " + goal + " done (" + pct + ")" : st.Count("Patient") + " patients, " + st.Count("Image") + " images on this PC";
            if (care.Total > 0 && care.Free < Care.Low && (DateTime.Now - lowTold).TotalHours > 12) { lowTold = DateTime.Now; Log("Low space: " + Care.Size(care.Free) + " free"); tray.ShowBalloonTip(20000, "This PC is running out of space", "Only " + Care.Size(care.Free) + " is free on drive " + Path.GetPathRoot(root) + " New X-rays may soon not be saved. Click here to move the database.", ToolTipIcon.Warning); }
            WatchUpdates(); WatchServer(); if (!Visible && big.Tag != null) return; big.Tag = this; bool on = File.Exists(IniFile) && Ini.Get(IniFile, "Database", "Remote") == "1" && Ini.Get(IniFile, "Database", "ServerIP") == "127.0.0.1" && Ini.Get(IniFile, "Database", "ServerPort") == port.ToString();
            mode.Text = on ? "DS Viewer uses the synced database." : "DS Viewer still uses its own database. \"Copy and switch over\" copies everything, checks it, and only then switches."; busy.Text = working ?? ""; var w = System.Text.RegularExpressions.Regex.Match(busy.Text, @" (\d+) of (\d+)"); job.Visible = w.Success; if (w.Success) job.Part = double.Parse(w.Groups[1].Value) / Math.Max(1, double.Parse(w.Groups[2].Value));
            bool idle = working == null; import.Enabled = useSync.Enabled = idle && !on; copyOnly.Enabled = idle; useOwn.Enabled = idle && on; far.Enabled = archive.Enabled = idle; restore.Enabled = idle && st.Count("Patient") == 0;
            int bad = st.DamagedCount; string last = st.LastBackup; space.Text = (care.BackupProblem != "" ? "Database backup failed: " + care.BackupProblem : last == "" ? "No database backup yet." : "Last daily database backup: " + Day(last) + ".") + "\r\n" + FarText() + (bad > 0 ? "\r\n" + bad + " damaged file(s) waiting for a good copy." : ""); space.ForeColor = bad > 0 || care.BackupProblem != "" || care.Far.Problem != "" ? Look.Warn : Look.Soft;
            page.Enabled = sync != null; decide.Text = sync == null ? "Available once this PC is linked." : sync.Decisions > 0 ? sync.Decisions + " item(s) need your decision on the PC Sync page." : "Conflicts, merging and deleted items are on the PC Sync page."; decide.ForeColor = sync != null && sync.Decisions > 0 ? Look.C(0x8A4A08) : Look.Soft;
            long gone = st.ArchivedCount; archived.Text = gone == 0 ? "Nobody is archived" : gone + (gone == 1 ? " patient archived" : " patients archived");
            tops[0].Text = on ? "Uses the synced database" : "Uses its own database"; texts[0].Text = on ? "Keeps working when the server is offline." : "Not synced yet. Choose Change to copy everything and switch over."; doors[0].Enabled = true;
            string known = LinkName; bool sick = host != null && host.State == HubHost.Failed; tops[1].Text = host != null ? (sick ? "The server is not running" : host.State == HubHost.Running ? "This PC is the server" : "Starting the server...") : sync == null ? "Not linked" : sync.Online ? (known == "" ? "Connected" : "Linked as \u201C" + known + "\u201D") : "Offline"; texts[1].Text = sick ? host.Problem : host != null && wall == 0 ? "Windows Firewall keeps the other PCs out. See the Server page." : sync == null ? (host != null ? "One moment..." : "Link this PC to sync with the others.") : sync.Decisions > 0 ? sync.Decisions + (sync.Decisions == 1 ? " item needs" : " items need") + " your decision." : host != null && sync.Online ? "The other PCs link to " + ServerAddress + "." : sync.Online ? "Nothing needs your decision." : sync.Problem; doors[1].Text = sick || host != null && wall == 0 ? "Show the server" : sync == null ? "Link this PC" : "Open PC Sync page"; texts[1].ForeColor = decide.ForeColor;
            bool trouble = bad > 0 || care.BackupProblem != "" || care.Far.Problem != ""; tops[2].Text = "Database is on drive " + Path.GetPathRoot(root).TrimEnd('\\'); texts[2].Visible = trouble; mini.Visible = !trouble; texts[2].Text = care.BackupProblem != "" ? "Database backup failed: " + care.BackupProblem : bad > 0 ? bad + " damaged file(s) waiting for a good copy." : FarText(); texts[2].ForeColor = space.ForeColor; tops[3].Text = archived.Text; texts[3].Text = "For patients inactive for 10 years or more."; doors[3].Enabled = idle; ShowDrives(idle); ShowLink(t); ShowUpdates();
        }
        void ShowDrives(bool idle)
        {
            drives.Look(root, st.Meta("old"), care.Used, 10); var l = drives.List; mini.Display(l, 2); if (rows.Count != l.Count)
            {
                float k; using (var g = CreateGraphics()) k = g.DpiX / 96; driveList.SuspendLayout(); driveList.AutoScrollPosition = Point.Empty; foreach (var r in rows) r.Dispose(); rows.Clear(); driveList.Controls.Clear();
                for (int i = 0; i < l.Count; i++) { var r = new DriveRow(); r.SetBounds(0, i * 84, 656, 76); r.Scale(new SizeF(k, k)); r.Act.Click += (o, e) => DriveAct(r.Fact); rows.Add(r); driveList.Controls.Add(r); } driveList.ResumeLayout();
            }
            for (int i = 0; i < l.Count; i++) rows[i].Display(l[i], idle);
        }
        void DriveAct(DriveFact f) { if (f.Here) Guarded(() => Process.Start("explorer.exe", "\"" + root + "\"")); else if (f.Old) DropOld(); else MoveData(f.Path); drives.Again(); }

        // ---- updates
        public static string FeedAt = Updater.Feed, UpdatesIn = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName, "updates"), SetupMore = ""; public static int LookAfter = 60, RestFor = 300;
        static string OwnSetup { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DS Viewer Sync Setup.exe"); } }
        DateTime installing = DateTime.MinValue, restSince = DateTime.MinValue;
        void StartUpdates()
        {
            upAuto.Checked = st.Meta("autoupdate") != "0"; string v = Current.ToString(3), was = st.Meta("version"), tried = st.Meta("updating"); st.Meta("version", v); st.Meta("updating", "");
            if (!string.IsNullOrEmpty(tried) && tried != v) Log("Version " + tried + " was not installed; version " + v + " keeps working"); if (was != null && was != v) { Log("This is now version " + v + " (it was " + was + ")"); shownNews = "DS Viewer Sync is now version " + v + "."; }
            if (!File.Exists(OwnSetup)) return; up = new Updater(FeedAt, UpdateKey.Public, UpdatesIn, Current, Log); up.Tidy(); up.Start(LookAfter);
        }
        string shownNews;
        string SetupArgs() { string run = ""; foreach (var x in Args) if (x != "--tray") run += " \"" + x + "\""; if (!Visible) run += " --tray"; return "/quiet /dsv \"" + Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')) + "\" /port " + port + (run == "" ? "" : " /run " + Convert.ToBase64String(Encoding.UTF8.GetBytes(run.Trim()))) + (SetupMore == "" ? "" : " " + SetupMore); }
        void InstallUpdate()
        {
            var u = up == null ? null : up.Ready; if (u == null || working != null) return; if (ViewerRunning()) { Guarded(() => { throw new InvalidOperationException("Close DS Viewer first."); }); return; }
            string v = u.Number.ToString(3); working = "Making a database backup before the update..."; Tick(); new Thread(() =>
            {
                string err = null; try { st.Backup(true); } catch (Exception e) { err = e.Message; } try { BeginInvoke((Action)(() =>
                {
                    working = null; if (err == null) try { int n; int.TryParse(st.Meta("tries " + v), out n); st.Meta("tries " + v, (n + 1).ToString()); st.Meta("updating", v); Log("Installing version " + v); up.Install(u, OwnSetup, SetupArgs()); installing = DateTime.Now; } catch (Exception e) { err = e.Message; }
                    if (err != null) { restSince = DateTime.Now; Log("The update was not installed: " + err); if (Visible) MessageBox.Show(this, "The update was not installed.\n\n" + err, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); } Tick();
                })); } catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }
        void GoBack()
        {
            string v = up.Previous; if (v == null || working != null) return; if (ViewerRunning()) { Guarded(() => { throw new InvalidOperationException("Close DS Viewer first."); }); return; }
            if (MessageBox.Show(this, "Go back to version " + v + "?\n\nYour patients and X-rays stay as they are. This program closes and opens again. Version " + Current.ToString(3) + " will not be installed by itself any more, but you can still choose it here.", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Guarded(() => { st.Backup(true); st.Meta("skip", Current.ToString(3)); Log("Going back to version " + v); up.Back(SetupArgs()); installing = DateTime.Now; }); Tick();
        }
        // by itself only when nobody is working: DS Viewer closed for a while, this window closed, nothing to copy, send or fetch
        bool Quiet() { return working == null && !Visible && OwnedForms.Length == 0 && (sync == null || !sync.Online || st.Pending == 0 && sync.MissingCount == 0) && !ViewerRunning(); }
        void WatchUpdates()
        {
            if (shownNews != null) { tray.ShowBalloonTip(10000, AppName, shownNews, ToolTipIcon.Info); shownNews = null; } if (up == null) return; if (installing != DateTime.MinValue) { if ((DateTime.Now - installing).TotalSeconds < 90) return; installing = restSince = DateTime.MinValue; Log("The installer did not finish"); }
            var u = up.Ready; if (u == null || !upAuto.Checked) { restSince = DateTime.MinValue; return; } string v = u.Number.ToString(3); int n; int.TryParse(st.Meta("tries " + v), out n); if (n >= 2 || st.Meta("skip") == v || !Quiet()) { restSince = DateTime.MinValue; return; }
            if (restSince == DateTime.MinValue) restSince = DateTime.Now; else if ((DateTime.Now - restSince).TotalSeconds >= RestFor) InstallUpdate();
        }
        void ShowUpdates()
        {
            var u = up == null ? null : up.Ready; string back = up == null ? null : up.Previous; upNow.Visible = u != null && installing == DateTime.MinValue; upNow.Enabled = working == null; upBack.Visible = back != null; upBack.Text = "Back to version " + back + "..."; upBack.Enabled = working == null && installing == DateTime.MinValue; upLook.Enabled = up != null && !up.Busy; upAuto.Enabled = up != null;
            string s; if (installing != DateTime.MinValue) { s = "Installing..."; upBand.Display(Band.Busy, "Installing...", "This window closes and opens again by itself."); }
            else if (up == null) { s = "Updates are off"; upBand.Display(Band.Grey, "Updates are off", "This copy was not installed with the installer.", Look.Down); }
            else if (u != null) { string v = u.Number.ToString(3); s = v + " is ready"; upBand.Display(Band.Busy, "Version " + v + " is ready", upAuto.Checked && st.Meta("skip") != v ? "Downloaded and checked. Installs by itself after DS Viewer and this window have been closed for a while." : "Downloaded and checked.", Look.Down); }
            else if (up.Busy) { s = "Looking..."; upBand.Display(Band.Busy, "Looking for updates...", ""); }
            else if (up.Problem != "") { s = "Could not look"; upBand.Display(Band.Care, "Could not look for updates", up.Problem + " It is tried again later."); }
            else if (up.Looked == DateTime.MinValue) { s = "Looking soon"; upBand.Display(Band.Grey, "Not looked for updates yet", "This happens by itself a minute after the start.", Look.Down); }
            else { s = "Up to date"; upBand.Display(Band.Good, "This is the newest version", "New versions are fetched by themselves."); }
            if (upShort.Text != s) { upShort.Text = s; upShort.ForeColor = u != null ? Look.Main : Look.Soft; upShort.Font = u != null ? Look.Bold(9f) : new Font("Segoe UI", 9f); }
            string news = u == null ? "When a new version is ready, its changes are listed here before anything is installed." : "\u2022  " + string.Join("\r\n\u2022  ", u.Notes.ToArray()); if (upNews.Text != news) upNews.Text = news; upLooked.Text = up == null || up.Looked == DateTime.MinValue ? "" : "Last looked for updates " + up.Looked.ToString("dd/MM/yyyy") + " at " + up.Looked.ToString("HH:mm");
        }
        string FarText() { string f = Outside.Folder(root); if (f == null) return "No second backup place chosen."; if (care.Far.Problem != "") return "Second backup: " + care.Far.Problem + "."; string w = Outside.WithImages(root) ? " with images" : ", records only"; return care.Far.Left > 0 ? "Second backup: " + care.Far.Left + " image(s) to go." : care.Far.Done == DateTime.MinValue ? "Second backup is being made." : "Second backup on " + Path.GetPathRoot(f) + w + ": up to date."; }
        void ChooseBackup()
        {
            bool images = Outside.Folder(root) == null || Outside.WithImages(root); string cur = Outside.Folder(root); string now = cur == null ? "" : cur.EndsWith(Path.Combine("DS Viewer Sync Backup", Environment.MachineName)) ? Path.GetDirectoryName(Path.GetDirectoryName(cur)) : cur;
            string d = AskFolder("Backup place", "Choose another drive or a network folder. The daily database copies always stay in the database folder too.", "Save", now, "", true, ref images); if (d == null) return;
            if (d == "") { care.Far.Choose(null, false); Log("No second backup place any more. The backups already made were kept."); Tick(); return; }
            Guarded(() =>
            {
                string p = Outside.Check(root, d); if (p != null) throw new IOException(p); long t; if (images && !d.StartsWith("\\\\")) { long need = Care.SizeOf(Path.Combine(root, "files")); if (Care.FreeOn(d, out t) < need + (1L << 30)) throw new IOException("Not enough space there: " + Care.Size(need + (1L << 30)) + " is needed."); }
                if (string.Equals(Path.GetPathRoot(d), Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase) && MessageBox.Show(this, "This is the same drive as the database. If that drive fails, both are gone.\n\nUse it anyway?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                string f = d == now && cur != null ? cur : Outside.Inside(d); Directory.CreateDirectory(f); care.Far.Choose(f, images); care.Soon(); Log("Second backup place: " + f + (images ? ", with images" : ", records only"));
            }); Tick();
        }
        void RestoreData()
        {
            if (ViewerRunning()) { Guarded(() => { throw new InvalidOperationException("Close DS Viewer first."); }); return; } bool x = false; string d = AskFolder("Restore from a backup", "Choose the drive or folder that holds the backup. This is only possible while this PC has no patients yet.", "Restore", "", "", false, ref x); if (string.IsNullOrEmpty(d)) return;
            timer.Stop(); if (sync != null) sync.Stop(); srv.Stop(); care.Stop(); st.Dispose(); string m; try { m = "Restored from " + Outside.Restore(root, d) + ". The images follow by themselves. Link this PC to the server again if it asks for it."; } catch (Exception e) { m = "Not restored: " + e.Message; } Log(m); MessageBox.Show(this, m, AppName); Again(); quitting = stopped = true; Close();
        }
        bool stopped;
        static string Day(string s) { DateTime d; return DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d) ? d.ToString("dd/MM/yyyy HH:mm") : s; }
        // the manager page: of this PC's own server, or of the server app, which asks for its login
        void OpenPage() { Guarded(() => { if (host != null) { Process.Start(host.Page()); return; } if (st.Meta("serverPc") == "1") { MessageBox.Show(this, "The PC Sync page shows patient data without a password, so it only opens on the server PC itself. Open it there, from DS Viewer Sync.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); return; } var h = HubLink.Parse(st.Meta("address"), new string('0', 48) + "." + new string('0', 64)).Host; Process.Start("http://" + (h.Contains(":") ? "[" + h + "]" : h) + ":3947/#sync"); }); }

        // ---- 3. storage
        void MoveData(string to)
        {
            if (ViewerRunning()) { Guarded(() => { throw new InvalidOperationException("Close DS Viewer first."); }); return; }
            string dest = AskPlace(to); if (dest == null) return; string p; try { p = Mover.Problem(st, dest); } catch (Exception e) { p = e.Message; } if (p != null) { Guarded(() => { throw new IOException(p); }); return; }
            Log("Moving the database to " + dest); working = "Copying the database..."; Tick();
            new Thread(() =>
            {
                string err = null; try { int n = 0; Mover.CopyFiles(st, dest, (i, all) => { if (++n % 20 == 0) working = "Copying and checking file " + i + " of " + all + "..."; }); } catch (Exception e) { err = e.Message; }
                BeginInvoke((Action)(() =>
                {
                    if (err == null && ViewerRunning()) err = "DS Viewer was opened meanwhile. Close it and start the move again; what was copied is used again."; if (err != null) { working = null; Tick(); Guarded(() => { throw new IOException("The database was not moved. " + err); }); return; }
                    timer.Stop(); if (sync != null) sync.Stop(); srv.Stop(); care.Stop();
                    try { Mover.Finish(st, dest, home); Log("The database now lives in " + dest + ". The old copy was kept."); } catch (Exception e) { Log("The database was not moved. " + e.Message); MessageBox.Show(this, "The database was not moved and nothing was lost.\n\n" + e.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                    Again(); working = null; quitting = true; Close();
                }));
            }) { IsBackground = true }.Start();
        }
        // starts this program again once this one has closed
        static void Again() { string a = ""; foreach (var x in Args) if (x != "--tray") a += " \"" + x + "\""; Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 4 127.0.0.1 >nul & start \"\" \"" + Application.ExecutablePath + "\"" + a) { CreateNoWindow = true, UseShellExecute = false }); }
        public static string[] Args = new string[0];
        string ArchivePlace() { bool x = false; return AskFolder("Archive to a drive", "Choose the USB drive or folder for the archive file. It is kept there under a name with today's date.", "Continue", "", "", false, ref x); }
        string AskPlace(string to) { bool x = false; return AskFolder("Move database", "Choose a drive. It needs " + Care.Size(Care.SizeOf(root) + (1L << 30)) + " free. Everything is copied and checked first, and the old copy stays until you delete it.", "Move", to, AppName + " Data", false, ref x) ; }
        // null = cancelled, "" = none wanted (backup place only)
        string AskFolder(string title, string text, string ok, string now, string sub, bool backup, ref bool images)
        {
            using (var f = new Form { Text = title, Font = Font, ClientSize = new Size(500, backup ? 264 : 236), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, BackColor = Color.White })
            {
                var box = new TextBox { Text = now }; var list = new ListBox(); var pick = new FlatBtn { Text = "Browse..." }; var go = new FlatBtn { Text = ok, DialogResult = DialogResult.OK }; var no = new FlatBtn { Text = "Cancel", DialogResult = DialogResult.Cancel }; var none = new FlatBtn { Text = "No second backup", DialogResult = DialogResult.Ignore }; var with = new CheckBox { Text = "Also back up all images (recommended)", Checked = images }; var paths = new List<string>(); f.ForeColor = Look.Ink; go.Primary = true;
                foreach (var d in DriveInfo.GetDrives()) try { if (d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable || d.DriveType == DriveType.Network && sub == "")) { paths.Add(sub == "" ? d.Name : d.Name + sub); list.Items.Add(d.Name + "  " + d.VolumeLabel + "   " + Care.Size(d.AvailableFreeSpace) + " free of " + Care.Size(d.TotalSize) + (d.DriveType == DriveType.Removable && sub != "" ? "   (can be unplugged: not advised)" : "")); } } catch (IOException) { }
                int y = backup ? 220 : 192; Put(f, new Label { Text = text }, 14, 10, 472, 42); Put(f, list, 14, 56, 472, 78); Put(f, box, 14, 146, 366, 26); Put(f, pick, 388, 144, 98, 30); if (backup) { Put(f, with, 14, 182, 400, 26); if (now != "") Put(f, none, 14, y, 150, 32); } Put(f, go, 292, y, 94, 32); Put(f, no, 392, y, 94, 32); f.AcceptButton = go; f.CancelButton = no;
                list.SelectedIndexChanged += (o, e) => { if (list.SelectedIndex >= 0) box.Text = paths[list.SelectedIndex]; }; pick.Click += (o, e) => { using (var b = new FolderBrowserDialog()) if (b.ShowDialog(f) == DialogResult.OK) box.Text = sub == "" ? b.SelectedPath : Path.Combine(b.SelectedPath, sub); };
                Look.Fit(f); var r = f.ShowDialog(this); images = with.Checked; return r == DialogResult.Ignore ? "" : r == DialogResult.OK && box.Text.Trim() != "" ? box.Text.Trim() : null;
            }
        }
        void DropOld()
        {
            string o = st.Meta("old"); if (MessageBox.Show(this, "Delete the old copy in\n" + o + "\n\nEvery file at the new place is checked first. This cannot be undone.", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            working = "Checking the files before deleting the old copy..."; Tick(); new Thread(() => { string err = null; try { Mover.DeleteOld(st); Log("The old copy was deleted"); } catch (Exception e) { err = e.Message; } BeginInvoke((Action)(() => { working = null; drives.Again(); Tick(); if (err != null) Guarded(() => { throw new IOException(err); }); })); }) { IsBackground = true }.Start();
        }
        protected override void Dispose(bool d) { if (d) { tray.Dispose(); timer.Dispose(); } base.Dispose(d); }

        [STAThread]
        static void Main(string[] a)
        {
            Args = a; string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DS Viewer Sync"), dsv = null; int port = 7781; bool quiet = false;
            for (int i = 0; i < a.Length; i++) { if (a[i] == "--tray") quiet = true; else if (i + 1 < a.Length && a[i] == "--data") data = a[++i]; else if (i + 1 < a.Length && a[i] == "--port") port = int.Parse(a[++i]); else if (i + 1 < a.Length && a[i] == "--dsv") dsv = a[++i];
                // for tests only; whatever the address, an update is refused unless the owner signed it
                else if (i + 1 < a.Length && a[i] == "--feed") FeedAt = a[++i]; else if (i + 3 < a.Length && a[i] == "--server-test") { HubHost.OnlyHere = true; HubHost.Parts = a[++i]; HubHost.NodeUrl = a[++i]; HubHost.SyncPort = int.Parse(a[++i]); HubHost.WebPort = HubHost.SyncPort + 1; } else if (i + 1 < a.Length && a[i] == "--updates") UpdatesIn = a[++i]; else if (i + 1 < a.Length && a[i] == "--setup") SetupMore = a[++i].Replace('\'', '"'); else if (i + 1 < a.Length && a[i] == "--rest") { RestFor = int.Parse(a[++i]); LookAfter = 1; } }
            Look.SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); bool first; using (new Mutex(true, "DSViewerSync-" + port, out first))
            {
                if (!first) { MessageBox.Show(AppName + " is already running. Look for its round icon next to the clock.", AppName); return; }
                // after an unexpected error the program starts again by itself, because DS Viewer depends on it
                string again = string.Join(" ", Array.ConvertAll(a, x => "\"" + x + "\"")) + (quiet ? "" : " --tray"); AppDomain.CurrentDomain.UnhandledException += (o, e) => { try { File.AppendAllText(Path.Combine(data, "log.txt"), DateTime.Now + "  Restarting after: " + e.ExceptionObject + "\r\n"); if ((DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds > 60) Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout /t 3 /nobreak >nul & start \"\" \"" + Application.ExecutablePath + "\" " + again) { CreateNoWindow = true, UseShellExecute = false }); } catch (Exception) { } Environment.Exit(1); };
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                // a moved database on a drive that is not there (yet): wait, ask, but never start with an empty one
                for (int i = 0; i < 20 && quiet && DataPlace.Lost(data); i++) Thread.Sleep(3000);
                while (DataPlace.Lost(data)) if (MessageBox.Show("The database was not found in\n" + DataPlace.Resolve(data) + "\n\nConnect or switch on that drive and choose Retry. DS Viewer cannot open until then.", AppName, MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) != DialogResult.Retry) return;
                TrayForm f; try { f = new TrayForm(data, port, dsv); } catch (System.Net.Sockets.SocketException) { MessageBox.Show("Port " + port + " is already used by another program (perhaps runyes-Server). Close that program and start " + AppName + " again.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); return; } catch (Exception e) { MessageBox.Show("Cannot start: " + e.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
                using (f) using (var q = new EventWaitHandle(false, EventResetMode.AutoReset, "DSViewerSync-quit-" + port)) { var h = f.Handle; var ff = f; var qq = q;
                    // the installer asks this way before it replaces or removes the program; work in progress is finished first
                    new Thread(() => { try { while (true) { qq.WaitOne(); bool ok = false; ff.Invoke((Action)(() => { if (ff.working == null && ff.OwnedForms.Length == 0) { ff.quitting = ok = true; ff.Close(); } })); if (ok) return; } } catch (ObjectDisposedException) { } catch (InvalidOperationException) { } }) { IsBackground = true }.Start(); if (!quiet) f.Show(); Application.Run(); }
            }
        }
        protected override void OnFormClosed(FormClosedEventArgs e) { base.OnFormClosed(e); Application.ExitThread(); }
    }
}

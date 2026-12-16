// The window behind "Archive...": put long inactive patients into a file, or bring patients back from one.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DsvCompanion
{
    class ArchiveForm : Form
    {
        readonly Store st; readonly SyncClient sync; readonly Func<string> place; readonly Action<string> log; string open; volatile bool busy; List<ArchivePatient> shown = new List<ArchivePatient>(); int shownYears;
        readonly NumericUpDown years = new NumericUpDown(); readonly CheckedListBox list = new CheckedListBox(); readonly Label head = new Label(), state = new Label(); readonly FlatBtn show = new FlatBtn(), file = new FlatBtn(), all = new FlatBtn(), go = new FlatBtn(), close = new FlatBtn();

        public ArchiveForm(Store store, SyncClient client, Func<string> askPlace, Action<string> logger)
        {
            st = store; sync = client; place = askPlace; log = logger; Text = "Archive"; Font = new Font("Segoe UI", 9.5f); ClientSize = new Size(640, 520); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; BackColor = Color.White;
            Put(new Label { Text = "Patients with no activity for a long time can be moved into a file on a USB drive. The file is checked before anything is removed, and patients can be brought back from it at any time." }, 16, 12, 608, 42);
            Put(new Label { Text = "No activity for at least (years)" }, 16, 66, 190, 22); years.Minimum = ArchiveFile.MinYears; years.Maximum = 100; Put(years, 208, 63, 56, 26); show.Text = "Show patients"; Put(show, 274, 61, 120, 30); file.Text = "Open an archive file..."; Put(file, 464, 61, 160, 30);
            Put(head, 16, 102, 480, 22); all.Text = "Tick none"; Put(all, 524, 98, 100, 28); Put(list, 16, 130, 608, 310); list.CheckOnClick = true; list.IntegralHeight = false; list.HorizontalScrollbar = true; state.ForeColor = Color.DimGray; Put(state, 16, 448, 608, 22); Put(go, 350, 478, 174, 32); close.Text = "Close"; Put(close, 532, 478, 92, 32);
            go.Primary = true; go.Text = "Archive to a drive..."; CancelButton = close; go.Enabled = all.Enabled = false; if (sync == null) { state.Text = "Link this PC to the server to archive patients. Opening a file works without it."; show.Enabled = false; }
            show.Click += (o, e) => ShowQuiet(); file.Click += (o, e) => OpenFile(); close.Click += (o, e) => Close(); go.Click += (o, e) => { if (open == null) Archive(); else BringBack(); };
            all.Click += (o, e) => { bool on = list.CheckedItems.Count == 0; for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, on); all.Text = on ? "Tick none" : "Tick all"; }; FormClosing += (o, e) => { if (busy) e.Cancel = true; }; ForeColor = Look.Ink; Look.Fit(this);
        }
        void Put(Control c, int x, int y, int w, int h) { c.SetBounds(x, y, w, h); Controls.Add(c); }
        void Say(string t) { try { BeginInvoke((Action)(() => state.Text = t)); } catch (InvalidOperationException) { } }
        // runs the work beside the window; the window stays open until it is done
        void Run(Action work, Action<string> done)
        {
            busy = true; foreach (Control c in Controls) if (c is Button || c == list || c == years) c.Enabled = false;
            new Thread(() => { string err = null; try { work(); } catch (Exception e) { err = e.Message; } BeginInvoke((Action)(() => { busy = false; foreach (Control c in Controls) c.Enabled = true; show.Enabled = sync != null; go.Enabled = all.Enabled = list.Items.Count > 0; state.Text = ""; if (err != null) { log("Archive: " + err); MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); } done(err); })); }) { IsBackground = true }.Start();
        }
        static string Date(string d) { DateTime t; return DateTime.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) ? t.ToString("dd/MM/yyyy") : "unknown"; }
        void Fill(List<ArchivePatient> l, bool tick)
        {
            shown = l; list.BeginUpdate(); list.Items.Clear(); foreach (var p in l) list.Items.Add(p.Label + "   last activity " + Date(p.Last) + ", " + p.Images + (p.Images == 1 ? " image" : " images") + (p.Size > 0 ? ", " + Care.Size(p.Size) : "") + (open == null ? p.Hidden ? "   (already hidden)" : "" : p.Hidden ? "" : "   (is in DS Viewer)"), tick); list.EndUpdate(); all.Text = tick ? "Tick none" : "Tick all"; go.Enabled = all.Enabled = l.Count > 0;
        }
        List<ArchivePatient> Ticked() { var l = new List<ArchivePatient>(); foreach (int i in list.CheckedIndices) l.Add(shown[i]); return l; }
        void ShowQuiet()
        {
            int y = (int)years.Value; List<ArchivePatient> l = null; state.Text = "Looking..."; Run(() => l = sync.Quiet(y), err => { if (err != null) return; open = null; shownYears = y; go.Text = "Archive to a drive..."; Fill(l, true); long s = 0; foreach (var p in l) s += p.Size; head.Text = l.Count == 0 ? "Nobody has been inactive for that long." : l.Count + (l.Count == 1 ? " patient, " : " patients, ") + Care.Size(s); });
        }
        void OpenFile()
        {
            string f; using (var d = new OpenFileDialog { Title = "Open an archive file", Filter = "DS Viewer archive|*.zip" }) { if (d.ShowDialog(this) != DialogResult.OK) return; f = d.FileName; } List<ArchivePatient> l = null;
            Run(() => l = ArchiveFile.Look(st, f), err => { if (err != null) return; open = f; go.Text = "Bring back to DS Viewer"; Fill(l, false); head.Text = Path.GetFileName(f) + ": " + l.Count + (l.Count == 1 ? " patient" : " patients"); });
        }
        void Archive()
        {
            var who = Ticked(); if (who.Count == 0) { state.Text = "Nobody is ticked."; return; } string d = place(); if (string.IsNullOrEmpty(d)) return;
            if (string.Equals(Path.GetPathRoot(d), Path.GetPathRoot(st.Root), StringComparison.OrdinalIgnoreCase) && MessageBox.Show(this, "This is the drive that holds the database, so no space is saved until you move the file elsewhere.\n\nUse it anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (MessageBox.Show(this, "Archive " + who.Count + (who.Count == 1 ? " patient" : " patients") + "?\n\nThey disappear from DS Viewer on every PC and their images are removed from the PCs. The server keeps its own copy for 30 more days. After that, the archive file is the only copy apart from any backups, so copy it to a second drive.\n\nThe file is not encrypted. Keep the drive locked away.\n\nDS Viewer stores no birth dates: untick patients who were children, because their records usually have to be kept longer.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ArchiveFile.Report r = null; int y = shownYears; Run(() => r = ArchiveFile.Create(st, sync, y, who, d, Say), err =>
            {
                if (err != null) return; sync.Now(); foreach (var f in r.Files) log("Archive made: " + f); log(r.Done + " patient(s) archived, " + r.Left.Count + " left out"); Fill(new List<ArchivePatient>(), true); head.Text = "";
                MessageBox.Show(this, r.Done + (r.Done == 1 ? " patient was" : " patients were") + " archived and the file was checked.\n\n" + string.Join("\n", r.Files) + (r.Left.Count > 0 ? "\n\nNot archived, because an image could not be found or there was new work: " + string.Join(", ", r.Left.GetRange(0, Math.Min(10, r.Left.Count))) + (r.Left.Count > 10 ? " and " + (r.Left.Count - 10) + " more" : "") : "") + (r.Files.Count > 0 ? "\n\nCopy it to a second drive, and use \"Safely remove\" before unplugging." : ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        }
        void BringBack()
        {
            var who = Ticked(); if (who.Count == 0) { state.Text = "Nobody is ticked."; return; } var u = new List<string>(); foreach (var p in who) u.Add(p.Uid); string f = open; int n = 0;
            Run(() => n = ArchiveFile.BringBack(st, f, u, Say), err => { if (sync != null) sync.Now(); if (err != null) return; log(n + " patient(s) brought back from " + Path.GetFileName(f)); Fill(ArchiveFile.Look(st, f), false); MessageBox.Show(this, n + (n == 1 ? " patient is" : " patients are") + " back in DS Viewer.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); });
        }
    }
}

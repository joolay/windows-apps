// The window behind "Show patients without images...": a list to check, and a button that clears the ticked ones.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace DsvCompanion
{
    class BlankForm : Form
    {
        readonly Store st; readonly SyncClient sync; readonly Action<string> log; List<BlankPatient> shown = new List<BlankPatient>(); bool busy;
        readonly CheckedListBox list = new CheckedListBox(); readonly Label head = new Label(), state = new Label(); readonly FlatBtn all = new FlatBtn(), none = new FlatBtn(), go = new FlatBtn(), close = new FlatBtn();

        public BlankForm(Store store, SyncClient client, Action<string> logger)
        {
            st = store; sync = client; log = logger; Text = "Patients without images"; Font = new Font("Segoe UI", 9.5f); ClientSize = new Size(640, 520); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; BackColor = Color.White;
            Put(new Label { Text = "These patients have no X-ray or photo. Not ticked by itself: added in the last 14 days, with a comment, or with images in the recycle bin." }, 16, 12, 608, 42);
            head.Font = new Font("Segoe UI Semibold", 10f); Put(head, 16, 66, 400, 24); all.Text = "Tick all"; Put(all, 424, 62, 96, 28); none.Text = "Tick none"; Put(none, 528, 62, 96, 28); list.CheckOnClick = true; list.IntegralHeight = false; list.HorizontalScrollbar = true; Put(list, 16, 98, 608, 342);
            state.ForeColor = Color.DimGray; Put(state, 16, 448, 608, 22); go.Primary = true; Put(go, 350, 478, 174, 32); close.Text = "Close"; Put(close, 532, 478, 92, 32); CancelButton = close;
            all.Click += (o, e) => Tick(true); none.Click += (o, e) => Tick(false); close.Click += (o, e) => Close(); go.Click += (o, e) => Clear(); list.ItemCheck += (o, e) => Count(list.CheckedItems.Count + (e.NewValue == CheckState.Checked ? 1 : 0) - (e.CurrentValue == CheckState.Checked ? 1 : 0)); FormClosing += (o, e) => { if (busy) e.Cancel = true; };
            ForeColor = Look.Ink; Look.Fit(this); Fill();
        }
        void Put(Control c, int x, int y, int w, int h) { c.SetBounds(x, y, w, h); Controls.Add(c); }
        void Count(int n) { go.Text = "Clear " + n + (n == 1 ? " patient" : " patients"); go.Enabled = n > 0 && !busy; }
        void Tick(bool on) { list.BeginUpdate(); for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, on); list.EndUpdate(); }
        static string Date(string d) { DateTime t; return DateTime.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) ? "added " + t.ToString("dd/MM/yyyy") : "no date"; }
        void Fill()
        {
            shown = st.Blanks(); int n = 0; list.BeginUpdate(); list.Items.Clear(); foreach (var p in shown) { list.Items.Add(p.Label + "   " + Date(p.Added) + (p.Studies > 0 ? ", " + p.Studies + (p.Studies == 1 ? " empty study" : " empty studies") : "") + (p.New ? "   (new)" : "") + (p.Binned > 0 ? "   (" + p.Binned + " in the recycle bin)" : "") + (p.Note != "" ? "   \u201C" + p.Note.Replace("\r", " ").Replace("\n", " ") + "\u201D" : ""), !p.Keep); if (!p.Keep) n++; } list.EndUpdate();
            head.Text = shown.Count == 0 ? "Every patient has at least one image." : shown.Count + (shown.Count == 1 ? " patient" : " patients") + " without images"; all.Enabled = none.Enabled = shown.Count > 0; Count(n);
        }
        void Clear()
        {
            var u = new List<string>(); foreach (int i in list.CheckedIndices) u.Add(shown[i].Uid); if (u.Count == 0) return;
            if (MessageBox.Show(this, "Clear " + u.Count + (u.Count == 1 ? " patient" : " patients") + "?\n\n" + (sync != null ? "They disappear from DS Viewer on every PC. They go to the recycle bin on the server, where they can be put back." : "They disappear from DS Viewer. This PC is not linked to a server, so there is no recycle bin: they can only come back by restoring a backup. A backup is made first."), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            busy = true; foreach (Control c in Controls) if (c is Button || c == list) c.Enabled = false; state.Text = "Clearing..."; int n = 0;
            new Thread(() =>
            {
                string err = null; try { st.Backup(true); n = st.ClearBlanks(u); } catch (Exception e) { err = e.Message; }
                BeginInvoke((Action)(() => { busy = false; foreach (Control c in Controls) c.Enabled = true; Fill(); if (sync != null) sync.Now(); if (err != null) { log("Clearing patients without images: " + err); state.Text = ""; MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; } log(n + " patient(s) without images cleared"); state.Text = n + " cleared." + (n < u.Count ? " " + (u.Count - n) + " kept: they have images now." : "") + " Press Refresh DS Viewer to see it there."; }));
            }) { IsBackground = true }.Start();
        }
    }
}
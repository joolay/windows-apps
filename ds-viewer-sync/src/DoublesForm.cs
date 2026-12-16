// The window behind "Possible duplicates...": two records that may be one person, next to each other, to merge or to keep apart.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DsvCompanion
{
    class DoublesForm : Form
    {
        readonly Store st; readonly SyncClient sync; readonly Action<string> log; List<DoubleItem> shown = new List<DoubleItem>(); bool busy; long undo; string undoText = "";
        readonly ListBox list = new ListBox(); readonly Label head = new Label(), state = new Label(); readonly RadioButton[] keep = { new RadioButton(), new RadioButton() }; readonly Label[] text = { new Label(), new Label() }; readonly FlowLayoutPanel[] pics = { new FlowLayoutPanel(), new FlowLayoutPanel() };
        readonly FlatBtn merge = new FlatBtn(), apart = new FlatBtn(), back = new FlatBtn(), close = new FlatBtn();

        public DoublesForm(Store store, SyncClient client, Action<string> logger)
        {
            st = store; sync = client; log = logger; Text = "Possible duplicates"; Font = new Font("Segoe UI", 9.5f); ClientSize = new Size(800, 600); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; BackColor = Color.White;
            Put(new Label { Text = "Patients with the same name or number, and names that differ by a few letters. Compare the X-rays and details before you merge: family members can look alike here." }, 16, 12, 768, 42);
            head.Font = new Font("Segoe UI Semibold", 10f); Put(head, 16, 60, 768, 24); list.IntegralHeight = false; list.HorizontalScrollbar = true; Put(list, 16, 88, 768, 150);
            for (int i = 0; i < 2; i++) { int x = 16 + i * 392; keep[i].Font = new Font("Segoe UI Semibold", 9.5f); keep[i].AutoEllipsis = true; keep[i].UseMnemonic = false; Put(keep[i], x, 248, 376, 24); text[i].UseMnemonic = false; text[i].AutoEllipsis = true; text[i].ForeColor = Look.Soft; Put(text[i], x + 18, 274, 358, 86); pics[i].BackColor = Look.Ground; pics[i].Padding = new Padding(4); Put(pics[i], x, 364, 376, 152); }
            state.ForeColor = Color.DimGray; state.AutoEllipsis = true; state.UseMnemonic = false; Put(state, 16, 524, 768, 22); back.Text = "Undo the merge"; Put(back, 16, 554, 140, 32); apart.Text = "Different people"; Put(apart, 396, 554, 140, 32); merge.Text = "Merge"; merge.Primary = true; Put(merge, 544, 554, 140, 32); close.Text = "Close"; Put(close, 692, 554, 92, 32); CancelButton = close;
            list.SelectedIndexChanged += (o, e) => Show2(); close.Click += (o, e) => Close(); merge.Click += (o, e) => Merge(); apart.Click += (o, e) => Apart(); back.Click += (o, e) => Undo(); FormClosing += (o, e) => { if (busy) e.Cancel = true; }; FormClosed += (o, e) => { for (int i = 0; i < 2; i++) Empty(i); };
            ForeColor = Look.Ink; Look.Fit(this); Buttons(); Shown += (o, e) => Work("Looking for duplicates...", () => sync.Doubles(), null);
        }
        void Put(Control c, int x, int y, int w, int h) { c.SetBounds(x, y, w, h); Controls.Add(c); }
        static string Day(string d, string before, string none) { DateTime t; return DateTime.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) ? before + t.ToString("dd/MM/yyyy") : none; }
        static string N(int n, string one, string more) { return n + " " + (n == 1 ? one : more); }
        DoubleItem Now { get { return list.SelectedIndex >= 0 && list.SelectedIndex < shown.Count ? shown[list.SelectedIndex] : null; } }
        void Buttons() { var d = Now; bool two = d != null && !busy; merge.Enabled = two; apart.Enabled = two && !d.Group; back.Visible = undo > 0; back.Enabled = !busy; list.Enabled = close.Enabled = !busy; keep[0].Enabled = keep[1].Enabled = two; }
        void Empty(int i) { while (pics[i].Controls.Count > 0) { var c = pics[i].Controls[0]; var p = c as PictureBox; if (p != null && p.Image != null) p.Image.Dispose(); c.Dispose(); } }
        void Show2()
        {
            var d = Now; for (int i = 0; i < 2; i++)
            {
                Empty(i); keep[i].Visible = text[i].Visible = pics[i].Visible = d != null; if (d == null) continue; var p = d.Two[i]; keep[i].Text = "Keep: " + p.Name; text[i].Text = "Number: " + (p.Number == "" ? "(none)" : p.Number) + "\n" + Day(p.Created, "Added ", "No date") + (i == 0 ? ", the older record" : "") + (p.Archived ? ", archived" : "") + "\n" + N(p.Studies, "study", "studies") + ", " + N(p.Images, "image", "images") + Day(p.Latest, ", newest ", "") + (p.Comment == "" ? "" : "\n" + p.Comment.Replace("\r", " ").Replace("\n", " "));
                int got = 0; foreach (var f in p.Pictures) { var b = Small(f); if (b == null) continue; got++; pics[i].Controls.Add(new PictureBox { Image = b, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(pics[i].Width / 2 - 14, pics[i].Height / 2 - 11), BackColor = Color.Black, Margin = new Padding(3) }); }
                if (got == 0) pics[i].Controls.Add(new Label { Text = p.Images == 0 ? "No images" : "No preview on this PC", AutoSize = true, ForeColor = Look.Soft, Margin = new Padding(6) });
            }
            keep[0].Checked = true; Buttons();
        }
        // a small copy, so that the file is not held open
        Image Small(string file)
        {
            try { var path = st.PathOf(file); if (!File.Exists(path)) return null; using (var m = new MemoryStream(File.ReadAllBytes(path))) using (var a = Image.FromStream(m)) { double k = Math.Min(1, 400.0 / Math.Max(a.Width, a.Height)); return new Bitmap(a, Math.Max(1, (int)(a.Width * k)), Math.Max(1, (int)(a.Height * k))); } } catch (Exception) { return null; }
        }
        void Fill(List<DoubleItem> l)
        {
            int at = Math.Max(0, list.SelectedIndex); shown = l; list.BeginUpdate(); list.Items.Clear(); foreach (var d in shown) list.Items.Add(d.Two[0].Label + "   and   " + d.Two[1].Label + "      " + d.Reason + (d.Score > 0 ? ", " + d.Score + "%" : "")); list.EndUpdate();
            head.Text = shown.Count == 0 ? "No possible duplicates." : N(shown.Count, "pair to check", "pairs to check"); if (shown.Count > 0) list.SelectedIndex = Math.Min(at, shown.Count - 1); Show2();
        }
        // asks the server beside the window; the list is always read again afterwards
        void Work(string what, Func<List<DoubleItem>> f, string done)
        {
            busy = true; Buttons(); state.Text = what; new Thread(() =>
            {
                List<DoubleItem> l = null; string err = null; try { l = f(); } catch (Exception e) { err = e.Message; }
                BeginInvoke((Action)(() => { busy = false; if (l != null) Fill(l); Buttons(); if (err != null) { log("Possible duplicates: " + err); state.Text = ""; MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; } if (done != null) { log(done); sync.Now(); } state.Text = done == null ? "" : done + " Press Refresh DS Viewer to see it there."; }));
            }) { IsBackground = true }.Start();
        }
        void Merge()
        {
            var d = Now; if (d == null) return; var to = d.Two[keep[1].Checked ? 1 : 0]; var from = d.Two[keep[1].Checked ? 0 : 1];
            if (MessageBox.Show(this, "Merge these two records?\n\n" + to.Label + " stays, also with this spelling.\nAll studies and X-rays of " + from.Label + " move to it, on every PC.\n\nYou can undo this here or on the PC Sync page.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Work("Merging...", () => { undo = sync.Merge(from.Uid, to.Uid); undoText = to.Name; return sync.Doubles(); }, "Merged into " + to.Label + ".");
        }
        void Apart() { var d = Now; if (d != null) Work("One moment...", () => { sync.NotDouble(d.Key); return sync.Doubles(); }, "Noted: two different people."); }
        void Undo() { long n = undo; Work("Undoing the merge...", () => { sync.Unmerge(n); undo = 0; return sync.Doubles(); }, "The merge of " + undoText + " was undone."); }
    }
}
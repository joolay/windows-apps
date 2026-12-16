using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("DSV Companion")]
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")]

namespace DsvCompanion
{
    public class MainForm : Form
    {
        readonly TextBox root = new TextBox(), host = new TextBox(), port = new TextBox(), called = new TextBox(), calling = new TextBox();
        readonly ListView list = new ListView(); readonly TextBox logBox = new TextBox(); readonly ProgressBar bar = new ProgressBar();
        readonly Button test = B("Test connection"), refresh = B("Refresh list"), send = B("Send ticked patients"), stop = B("Stop");
        readonly CheckBox all = new CheckBox { Text = "Tick all", AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
        readonly CheckBox auto = new CheckBox { Text = "Auto-send (everything not sent yet, then new images)", AutoSize = true, Margin = new Padding(12, 8, 3, 3) };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15000 };
        Uploader active; bool busy, closing; string lastAuto = "";

        static Button B(string t) { return new Button { Text = t, AutoSize = true, Padding = new Padding(6, 2, 6, 2) }; }

        public MainForm()
        {
            Text = "DS Viewer to DICOM server " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3); Font = new Font("Segoe UI", 9f); ClientSize = new Size(860, 640); MinimumSize = new Size(720, 480); StartPosition = FormStartPosition.CenterScreen;
            var s = Settings.Load(); root.Text = s.Root; host.Text = s.Host; port.Text = s.Port.ToString(); called.Text = s.Called; calling.Text = s.Calling;

            var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(10, 10, 10, 0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            Add(grid, "DS Viewer folder", root, 0, 0); grid.SetColumnSpan(root, 3);
            Add(grid, "Server address", host, 0, 1); Add(grid, "Port", port, 2, 1);
            Add(grid, "Server AE title", called, 0, 2); Add(grid, "This PC's AE title", calling, 2, 2);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(7, 4, 7, 4) };
            stop.Enabled = false; buttons.Controls.AddRange(new Control[] { test, refresh, send, stop, all, auto });

            list.Dock = DockStyle.Fill; list.View = View.Details; list.CheckBoxes = true; list.FullRowSelect = true;
            list.Columns.Add("Patient", 260); list.Columns.Add("Number", 170); list.Columns.Add("Images", 80); list.Columns.Add("Already sent", 100); list.Columns.Add("Not available", 100);
            logBox.Dock = DockStyle.Bottom; logBox.Multiline = true; logBox.ReadOnly = true; logBox.Height = 170; logBox.ScrollBars = ScrollBars.Vertical; logBox.BackColor = SystemColors.Window;
            bar.Dock = DockStyle.Bottom; bar.Height = 14;
            Controls.Add(list); Controls.Add(buttons); Controls.Add(grid); Controls.Add(bar); Controls.Add(logBox);

            test.Click += delegate { var c = Read(true); if (c != null) Run(delegate { new Uploader(c, Log).Test(); Log("Connection works: " + c.Destination); }, false); };
            refresh.Click += delegate { Reload(); };
            send.Click += delegate { SendTicked(); };
            stop.Click += delegate { auto.Checked = false; if (active != null) active.Cancel = true; };
            all.CheckedChanged += delegate { foreach (ListViewItem i in list.Items) i.Checked = all.Checked; };
            auto.CheckedChanged += delegate
            {
                if (!auto.Checked) { timer.Stop(); Enable(); Log("Auto-send is off."); return; }
                if (Read(true) == null) { auto.Checked = false; return; }
                lastAuto = ""; Log("Auto-send is on. Keep this window open."); timer.Start(); Enable(); AutoPass();
            };
            timer.Tick += delegate { AutoPass(); };
            Shown += delegate { Reload(); };
            FormClosing += delegate { closing = true; timer.Stop(); if (active != null) active.Cancel = true; };
        }
        static void Add(TableLayoutPanel g, string label, TextBox box, int col, int row)
        {
            g.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) }, col, row);
            box.Dock = DockStyle.Fill; box.AccessibleName = label; g.Controls.Add(box, col + 1, row);
        }
        void Ui(Action a) { if (closing || !IsHandleCreated) return; try { BeginInvoke(a); } catch (InvalidOperationException) { } }
        void Log(string t) { Ui(delegate { if (logBox.TextLength > 400000) logBox.Clear(); logBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + t + "\r\n"); }); }

        Settings Read(bool needServer)
        {
            int p; int.TryParse(port.Text, out p);
            var c = new Settings { Root = root.Text.Trim(), Host = host.Text.Trim(), Port = p, Called = called.Text.Trim(), Calling = calling.Text.Trim() };
            if (needServer) { var e = c.Problem(); if (e != null) { MessageBox.Show(this, e, Text); return null; } try { c.Save(); } catch (Exception x) { Log("Settings not saved: " + x.Message); } }
            return c;
        }
        void Enable()
        {
            bool free = !busy && !auto.Checked; test.Enabled = refresh.Enabled = send.Enabled = free; stop.Enabled = busy || auto.Checked;
            foreach (var t in new[] { root, host, port, called, calling }) t.Enabled = free;
        }
        void Run(Action work, bool reload)
        {
            if (busy) return; busy = true; Enable();
            var t = new Thread(delegate ()
            {
                try { work(); } catch (Exception e) { Log("Problem: " + e.Message); }
                Ui(delegate { busy = false; active = null; bar.Value = 0; Enable(); if (reload) Reload(); });
            }); t.IsBackground = true; t.Start();
        }
        class Row { public string Key, Name, No; public int Total, Sent, Missing; }
        void Reload()
        {
            var c = Read(false);
            Run(delegate
            {
                var cat = Catalog.Load(c.Root); var up = new Uploader(c, Log); var rows = new List<Row>(); Row r = null;
                foreach (var m in cat.Images)
                {
                    if (r == null || r.Key != m.PatientKey) { r = new Row { Key = m.PatientKey, Name = (m.Last + ", " + m.First).Trim(',', ' '), No = m.PatientId }; rows.Add(r); }
                    r.Total++; if (m.File == null) r.Missing++; else if (up.IsSent(m)) r.Sent++;
                }
                foreach (var w in cat.Warnings) Log("Note: " + w);
                Ui(delegate
                {
                    list.BeginUpdate(); list.Items.Clear();
                    foreach (var x in rows) list.Items.Add(new ListViewItem(new[] { x.Name, x.No, x.Total.ToString(), x.Sent.ToString(), x.Missing.ToString() }) { Tag = x.Key, Checked = all.Checked });
                    list.EndUpdate();
                });
                Log(rows.Count + " patient(s) with " + cat.Images.Count + " image(s).");
            }, false);
        }
        void Progress(int n, int total) { Ui(delegate { bar.Maximum = Math.Max(1, total); bar.Value = Math.Min(n, bar.Maximum); }); }
        void SendTicked()
        {
            var keys = new HashSet<string>(); foreach (ListViewItem i in list.CheckedItems) keys.Add((string)i.Tag);
            if (keys.Count == 0) { MessageBox.Show(this, "Tick at least one patient first.", Text); return; }
            var c = Read(true); if (c == null) return;
            if (MessageBox.Show(this, "Send the images of " + keys.Count + " patient(s) to " + c.Destination + "?", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            var up = active = new Uploader(c, Log);
            Run(delegate
            {
                var r = up.Send(Catalog.Load(c.Root).Images.FindAll(m => keys.Contains(m.PatientKey)), false, 0, Progress);
                Log("Done. Sent " + r.Sent + ", already there " + r.Already + ", skipped " + r.Skipped + ", failed " + r.Failed + ".");
            }, true);
        }
        void AutoPass()
        {
            if (busy) return; var c = Read(false); var up = active = new Uploader(c, Log);
            Run(delegate
            {
                var r = up.Send(Catalog.Load(c.Root).Images, false, 10, Progress); string sum = "Auto-send: sent " + r.Sent + ", failed " + r.Failed + ".";
                if (r.Sent > 0 || sum != lastAuto) Log(sum); lastAuto = sum;
            }, false);
        }
        [STAThread]
        static void Main() { Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); Application.Run(new MainForm()); }
    }
}

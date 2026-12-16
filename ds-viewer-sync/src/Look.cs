// The light look of DS Viewer Sync: colours, flat buttons, rounded cards and the menu on the left. Only drawing, no behaviour.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DsvCompanion
{
    static class Look
    {
        public static readonly Color Ground = C(0xF4F7F8), Line = C(0xDBE3E6), Ink = C(0x14262B), Soft = C(0x4C6067), Main = C(0x0B5C63), MainOver = C(0x08484E), Pick = C(0xE0EFF0), PickInk = C(0x0B4F56), Edge = C(0x9FB2B8), Warn = C(0xA32020);
        public static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
        // pictures from the icon font that comes with Windows
        public const string Home = "", Screen = "", Cloud = "", Disk = "", Box = "", List = "", Check = "", Arrows = "", Alert = "", Usb = "\uE88E", Down = "\uE896";
        public static Font Icons(float size) { return new Font("Segoe MDL2 Assets", size); }
        public static Font Bold(float size) { return new Font("Segoe UI Semibold", size); }
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        // sizes in the code are for a normal screen; this makes the window larger where Windows is set to 125 %, 150 %...
        public static void Fit(Form f) { f.AutoScaleDimensions = new SizeF(96, 96); f.AutoScaleMode = AutoScaleMode.Dpi; f.PerformAutoScale(); }
        public static GraphicsPath Round(Rectangle r, int d) { var p = new GraphicsPath(); p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p; }
        public static void Paint(Graphics g, Control c, Color fill, Color edge, int corner)
        {
            int d = Math.Max(2, (int)(corner * 2 * g.DpiX / 96)); g.Clear(c.Parent == null ? fill : c.Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; using (var p = Round(new Rectangle(0, 0, c.Width - 1, c.Height - 1), d)) { using (var b = new SolidBrush(fill)) g.FillPath(b, p); if (edge != Color.Empty) using (var n = new Pen(edge)) g.DrawPath(n, p); } g.SmoothingMode = SmoothingMode.Default;
        }
    }

    // a real button (keyboard, screen readers) that only looks different
    class FlatBtn : Button
    {
        public bool Primary, Nav; bool over, picked; public string Icon;
        public bool Picked { get { return picked; } set { if (picked == value) return; picked = value; Invalidate(); } }
        public FlatBtn() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; }
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Color back = Parent == null ? Color.White : Parent.BackColor, fill = Nav ? (picked ? Look.Pick : over ? Look.Ground : back) : !Enabled ? Look.C(0xEEF2F3) : Primary ? (over ? Look.MainOver : Look.Main) : over ? Look.Pick : Color.White, ink = Nav ? (picked ? Look.PickInk : Look.Soft) : !Enabled ? Look.C(0x75868C) : Primary ? Color.White : Look.Ink;
            Look.Paint(g, this, fill, Nav || Primary && Enabled ? Color.Empty : Enabled ? Look.Edge : Look.Line, 7); var r = ClientRectangle; var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            if (Nav) { int u = (int)(g.DpiX / 96 * 14), w = u * 2 + u / 2; using (var f = Look.Icons(12f)) TextRenderer.DrawText(g, Icon, f, new Rectangle(u - 3, 1, w, r.Height), ink, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix); r = new Rectangle(u + w, 0, r.Width - u - w, r.Height); } else flags |= TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g, Text, Font, r, ink, flags); if (Focused && ShowFocusCues) { g.SmoothingMode = SmoothingMode.AntiAlias; using (var p = Look.Round(new Rectangle(3, 3, Width - 7, Height - 7), 8)) using (var n = new Pen(Primary ? Color.White : Look.Main, 1.6f)) g.DrawPath(n, p); }
        }
    }

    class Card : Panel
    {
        public int Corner = 11; public Color Edge = Look.Line; public Card() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = Color.White; }
        protected override void OnPaintBackground(PaintEventArgs e) { Look.Paint(e.Graphics, this, BackColor, Edge, Corner); }
    }

    class Bar : Control
    {
        double part; public Color Fill = Look.Main, Rest = Look.Line; public Bar() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); TabStop = false; AccessibleRole = AccessibleRole.ProgressBar; }
        public double Part { get { return part; } set { value = Math.Max(0, Math.Min(1, value)); if (part == value) return; part = value; AccessibleName = (int)(value * 100) + " %"; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; int h = Height - 1, w = Width - 1; using (var p = Look.Round(new Rectangle(0, 0, w, h), h)) using (var b = new SolidBrush(Rest)) g.FillPath(b, p);
            if (part > 0) using (var p = Look.Round(new Rectangle(0, 0, Math.Max(h + 1, (int)(w * part)), h), h)) using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
        }
    }

    // a coloured bar that says how things stand: a sign, a short sentence and what it means
    class Band : Card
    {
        public const int Grey = 0, Good = 1, Busy = 2, Care = 3, Bad = 4; readonly Sign sign = new Sign(); readonly Label head = new Label(), text = new Label(); string shown = "";
        public Band(int textWidth) { Edge = Color.Empty; Corner = 13; head.Font = Look.Bold(15f); head.AutoEllipsis = text.AutoEllipsis = true; head.UseMnemonic = text.UseMnemonic = false; TrayForm.Put(this, sign, 22, 22, 48, 48); TrayForm.Put(this, head, 86, 15, textWidth, 32); TrayForm.Put(this, text, 88, 47, textWidth, 40); }
        public void Display(int mood, string title, string more, string icon = null)
        {
            string s = mood + title + "|" + more + icon; if (s == shown) return; shown = s; int[] back = { 0xE6ECEE, 0xDFF0EA, 0xE0ECF8, 0xFBECD9, 0xF9E3E3 }, ink = { 0x14262B, 0x12382C, 0x14344F, 0x4F2F07, 0x4C1010 }, dot = { 0x4C6067, 0x1B7A57, 0x256AA8, 0xAD5D0C, 0xA32020 }; string[] signs = { Look.Cloud, Look.Check, Look.Arrows, Look.Alert, Look.Alert };
            BackColor = Look.C(back[mood]); head.ForeColor = text.ForeColor = Look.C(ink[mood]); sign.Fill = Look.C(dot[mood]); sign.Icon = icon ?? signs[mood]; head.Text = title; text.Text = more; Invalidate(true);
        }
    }

    // the round sign in the state bar at the top
    class Sign : Control
    {
        public string Icon = Look.Check; public Color Fill = Look.Main; public Sign() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true); TabStop = false; }
        protected override void OnPaint(PaintEventArgs e) { var g = e.Graphics; g.Clear(Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; using (var b = new SolidBrush(Fill)) g.FillEllipse(b, 0, 0, Width - 1, Height - 1); using (var f = Look.Icons(16f)) TextRenderer.DrawText(g, Icon, f, ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix); }
    }
}

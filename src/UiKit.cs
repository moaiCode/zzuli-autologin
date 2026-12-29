using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ZzuliApp
{
    // ============================================================
    // 设计令牌（浅色 / 深色）
    // ============================================================
    public static class Theme
    {
        public static bool Dark = false;

        public static Color Bg, Card, Input, Sidebar;
        public static Color Border, BorderStrong;
        public static Color Text, Text2, Muted, Disabled;
        public static Color Accent, AccentHover, AccentPressed, AccentSoft, OnAccent;
        public static Color Ok, OkSoft, Warn, WarnSoft, Err, ErrSoft, Info, InfoSoft;
        public static Color OnDanger;

        static Theme() { Set(false); }

        public static Color Mix(Color a, Color b, double t)
        {
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static void Set(bool dark)
        {
            Dark = dark;
            if (!dark)
            {
                Bg = Color.FromArgb(0xF6, 0xF8, 0xFB);
                Card = Color.FromArgb(0xFF, 0xFF, 0xFF);
                Input = Color.FromArgb(0xF4, 0xF7, 0xFB);
                Sidebar = Color.FromArgb(0xFF, 0xFF, 0xFF);
                Border = Color.FromArgb(0xE2, 0xE8, 0xF0);
                BorderStrong = Color.FromArgb(0xCB, 0xD5, 0xE1);
                Text = Color.FromArgb(0x0F, 0x17, 0x2A);
                Text2 = Color.FromArgb(0x47, 0x55, 0x69);
                Muted = Color.FromArgb(0x64, 0x74, 0x8B);
                Disabled = Color.FromArgb(0x94, 0xA3, 0xB8);
                Accent = Color.FromArgb(0x17, 0x69, 0xDB);
                AccentHover = Color.FromArgb(0x12, 0x59, 0xC0);
                AccentPressed = Color.FromArgb(0x0F, 0x4D, 0xA6);
                AccentSoft = Color.FromArgb(0xE8, 0xF0, 0xFD);
                OnAccent = Color.White;
                OnDanger = Color.White;
                Ok = Color.FromArgb(0x0F, 0x7B, 0x45);
                OkSoft = Color.FromArgb(0xE6, 0xF4, 0xEC);
                Warn = Color.FromArgb(0xB4, 0x53, 0x09);
                WarnSoft = Color.FromArgb(0xFE, 0xF3, 0xE2);
                Err = Color.FromArgb(0xC6, 0x28, 0x28);
                ErrSoft = Color.FromArgb(0xFD, 0xEC, 0xEC);
                Info = Color.FromArgb(0x1D, 0x5F, 0xA8);
                InfoSoft = Color.FromArgb(0xE8, 0xF1, 0xFB);
            }
            else
            {
                Bg = Color.FromArgb(0x0F, 0x17, 0x22);
                Card = Color.FromArgb(0x18, 0x22, 0x30);
                Input = Color.FromArgb(0x11, 0x1B, 0x28);
                Sidebar = Color.FromArgb(0x0D, 0x15, 0x20);
                Border = Color.FromArgb(0x24, 0x32, 0x44);
                BorderStrong = Color.FromArgb(0x33, 0x46, 0x5C);
                Text = Color.FromArgb(0xF1, 0xF5, 0xF9);
                Text2 = Color.FromArgb(0xCB, 0xD5, 0xE1);
                Muted = Color.FromArgb(0xAD, 0xBA, 0xCA);
                Disabled = Color.FromArgb(0x64, 0x74, 0x8B);
                Accent = Color.FromArgb(0x4D, 0x9B, 0xFF);
                AccentHover = Color.FromArgb(0x6B, 0xAE, 0xFF);
                AccentPressed = Color.FromArgb(0x3A, 0x86, 0xEB);
                AccentSoft = Color.FromArgb(0x1C, 0x34, 0x54);
                OnAccent = Color.FromArgb(0x07, 0x12, 0x20);
                OnDanger = Color.FromArgb(0x2A, 0x0F, 0x12);
                Ok = Color.FromArgb(0x3D, 0xD6, 0x8C);
                OkSoft = Color.FromArgb(0x12, 0x33, 0x26);
                Warn = Color.FromArgb(0xFB, 0xBF, 0x24);
                WarnSoft = Color.FromArgb(0x3A, 0x2E, 0x12);
                Err = Color.FromArgb(0xFF, 0x7B, 0x7B);
                ErrSoft = Color.FromArgb(0x3A, 0x1F, 0x23);
                Info = Color.FromArgb(0x7C, 0xC0, 0xFF);
                InfoSoft = Color.FromArgb(0x16, 0x30, 0x4A);
            }
        }

        public static Color TextOf(string tone)
        {
            if (tone == "ok") return Ok;
            if (tone == "warn") return Warn;
            if (tone == "err") return Err;
            if (tone == "muted") return Muted;
            if (tone == "accent") return Accent;
            return Info;
        }

        public static Color SoftOf(string tone)
        {
            if (tone == "ok") return OkSoft;
            if (tone == "warn") return WarnSoft;
            if (tone == "err") return ErrSoft;
            if (tone == "muted") return Mix(Card, Border, 0.5);
            if (tone == "accent") return AccentSoft;
            return InfoSoft;
        }
    }

    // ============================================================
    // 绘图 / 测量 / 字体工具
    // ============================================================
    public static class Ui
    {
        public const float PTitle = 18f;      // 24 px
        public const float PSection = 12f;    // 16 px
        public const float PBody = 10.5f;     // 14 px
        public const float PSmall = 9f;       // 12 px
        public const float PTiny = 8.25f;     // 11 px

        public const TextFormatFlags FL = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags FC = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags FR = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags FW = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags FCW = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private static readonly Dictionary<string, Font> fontCache = new Dictionary<string, Font>();

        public static Font F(float pt) { return F(pt, FontStyle.Regular); }

        public static Font F(float pt, FontStyle st)
        {
            string key = ((int)Math.Round(pt * 10)) + "_" + (int)st;
            lock (fontCache)
            {
                Font f;
                if (fontCache.TryGetValue(key, out f) && f != null) return f;
                f = new Font("Microsoft YaHei UI", pt, st);
                fontCache[key] = f;
                return f;
            }
        }

        public static GraphicsPath RoundPath(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float rad, Color c)
        {
            using (GraphicsPath p = RoundPath(r, rad))
            using (SolidBrush b = new SolidBrush(c))
                g.FillPath(b, p);
        }

        public static void Round(Graphics g, float x, float y, float w, float h, float rad, Color fill, Color border, float bw)
        {
            RectangleF r = new RectangleF(x, y, w, h);
            using (GraphicsPath p = RoundPath(r, rad))
            {
                if (fill != Color.Empty)
                {
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                }
                if (border != Color.Empty && bw > 0)
                {
                    using (Pen pen = new Pen(border, bw)) g.DrawPath(pen, p);
                }
            }
        }

        public static void Card(Graphics g, RectangleF r)
        {
            Round(g, r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f, 12f, Theme.Card, Theme.Border, 1f);
        }

        public static Size Measure(Graphics g, string s, Font f)
        {
            if (s == null) s = "";
            return TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        public static void Txt(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags fl)
        {
            TextRenderer.DrawText(g, s == null ? "" : s, f, r, c, fl);
        }

        public static void Post(Control c, Action a)
        {
            try
            {
                if (c != null && c.IsHandleCreated && !c.IsDisposed && !c.Disposing) c.BeginInvoke(a);
            }
            catch { }
        }

        // 统一线性图标：18×18 逻辑网格
        public static void Icon(Graphics g, string key, RectangleF r, Color c, float stroke)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float sx = r.Width / 18f;
            float sy = r.Height / 18f;
            using (Pen p = new Pen(c, stroke))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                if (key == "overview")
                {
                    DrawIconRoundRect(g, p, r.X + 2.5f * sx, r.Y + 2.5f * sy, 5f * sx, 5f * sy, 1.4f * sx);
                    DrawIconRoundRect(g, p, r.X + 10.5f * sx, r.Y + 2.5f * sy, 5f * sx, 5f * sy, 1.4f * sx);
                    DrawIconRoundRect(g, p, r.X + 2.5f * sx, r.Y + 10.5f * sy, 5f * sx, 5f * sy, 1.4f * sx);
                    DrawIconRoundRect(g, p, r.X + 10.5f * sx, r.Y + 10.5f * sy, 5f * sx, 5f * sy, 1.4f * sx);
                }
                else if (key == "account")
                {
                    g.DrawEllipse(p, r.X + 6f * sx, r.Y + 2.5f * sy, 6f * sx, 6f * sy);
                    g.DrawArc(p, r.X + 2.5f * sx, r.Y + 10f * sy, 13f * sx, 10f * sy, 190, 160);
                }
                else if (key == "notify")
                {
                    // 铃铛：上半圆 + 两侧 + 底边 + 铃舌
                    g.DrawArc(p, r.X + 5f * sx, r.Y + 3f * sy, 8f * sx, 8f * sy, 180, 180);
                    g.DrawLine(p, r.X + 5f * sx, r.Y + 7f * sy, r.X + 4.2f * sx, r.Y + 12f * sy);
                    g.DrawLine(p, r.X + 13f * sx, r.Y + 7f * sy, r.X + 13.8f * sx, r.Y + 12f * sy);
                    g.DrawLine(p, r.X + 3.2f * sx, r.Y + 12.8f * sy, r.X + 14.8f * sx, r.Y + 12.8f * sy);
                    g.DrawArc(p, r.X + 7.5f * sx, r.Y + 14f * sy, 3f * sx, 2.5f * sy, 0, 180);
                }
                else if (key == "diag")
                {
                    PointF[] pts = new PointF[] {
                        new PointF(r.X + 1.5f * sx, r.Y + 9f * sy),
                        new PointF(r.X + 4.5f * sx, r.Y + 9f * sy),
                        new PointF(r.X + 6.5f * sx, r.Y + 4f * sy),
                        new PointF(r.X + 9f * sx, r.Y + 14f * sy),
                        new PointF(r.X + 11f * sx, r.Y + 7f * sy),
                        new PointF(r.X + 12.5f * sx, r.Y + 9f * sy),
                        new PointF(r.X + 16.5f * sx, r.Y + 9f * sy)
                    };
                    g.DrawLines(p, pts);
                }
                else if (key == "advanced")
                {
                    g.DrawLine(p, r.X + 2.5f * sx, r.Y + 4.5f * sy, r.X + 15.5f * sx, r.Y + 4.5f * sy);
                    g.DrawLine(p, r.X + 2.5f * sx, r.Y + 9f * sy, r.X + 15.5f * sx, r.Y + 9f * sy);
                    g.DrawLine(p, r.X + 2.5f * sx, r.Y + 13.5f * sy, r.X + 15.5f * sx, r.Y + 13.5f * sy);
                    using (SolidBrush b = new SolidBrush(c))
                    {
                        g.FillEllipse(b, r.X + 9.5f * sx, r.Y + 2.5f * sy, 4f * sx, 4f * sy);
                        g.FillEllipse(b, r.X + 4.5f * sx, r.Y + 7f * sy, 4f * sx, 4f * sy);
                        g.FillEllipse(b, r.X + 11.5f * sx, r.Y + 11.5f * sy, 4f * sx, 4f * sy);
                    }
                }
            }
            g.SmoothingMode = old;
        }

        private static void DrawIconRoundRect(Graphics g, Pen p, float x, float y, float w, float h, float rad)
        {
            using (GraphicsPath path = RoundPath(new RectangleF(x, y, w, h), rad))
                g.DrawPath(p, path);
        }

        public static void FocusRing(Graphics g, Rectangle r, float rad)
        {
            Round(g, 1.5f, 1.5f, r.Width - 4f, r.Height - 4f, Math.Max(3f, rad - 1f), Color.Empty, Theme.Accent, 1.5f);
        }
    }

    // 双缓冲面板
    public class SoftPanel : Panel
    {
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string app, string subId);
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Best effort; older Windows builds may retain native light scrollbars.
            if (AutoScroll)
                try { SetWindowTheme(Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null); } catch { }
        }

        public SoftPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            UpdateStyles();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            try { e.Graphics.Clear(BackColor); } catch { }
        }
    }

    // ============================================================
    // 通用自绘容器
    // ============================================================
    public class DrawBox : Control
    {
        public Color Fill = Color.Empty;
        public Color Border = Color.Empty;
        public float BorderWidth = 1f;
        public int Radius = 12;
        public Action<Graphics, Rectangle> PaintContent;

        public DrawBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Fill != Color.Empty || Border != Color.Empty)
                Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius, Fill, Border, BorderWidth);
            if (PaintContent != null) PaintContent(g, ClientRectangle);
        }
    }

    // ============================================================
    // 按钮
    // ============================================================
    public enum BtnKind { Primary, Ghost, Subtle, DangerGhost, Danger }

    public class FlatButton : Control
    {
        public BtnKind Kind = BtnKind.Primary;
        public int Radius = 8;
        private bool hover, down, focus;

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Ui.F(Ui.PBody, FontStyle.Bold);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }
        protected override void OnGotFocus(EventArgs e) { focus = true; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { focus = false; down = false; Invalidate(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
            {
                down = true;
                Invalidate();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
            {
                down = false;
                Invalidate();
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
            base.OnKeyUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color bg = Color.Empty, bd = Color.Empty, fg = Theme.Text;
            float bw = 1.1f;
            switch (Kind)
            {
                case BtnKind.Primary:
                    bg = down ? Theme.AccentPressed : (hover ? Theme.AccentHover : Theme.Accent);
                    fg = Theme.OnAccent;
                    break;
                case BtnKind.Ghost:
                    bg = hover ? Theme.AccentSoft : Color.Empty;
                    bd = hover ? Theme.Accent : Theme.BorderStrong;
                    fg = hover ? Theme.Accent : Theme.Text;
                    break;
                case BtnKind.Subtle:
                    bg = hover ? Theme.Mix(Theme.Input, Theme.Text, 0.06) : Theme.Input;
                    bd = Color.Empty;
                    fg = hover ? Theme.Text : Theme.Text2;
                    break;
                case BtnKind.DangerGhost:
                    bg = hover ? Theme.ErrSoft : Color.Empty;
                    bd = hover ? Theme.Err : Theme.BorderStrong;
                    fg = Theme.Err;
                    break;
                case BtnKind.Danger:
                    bg = down ? Theme.Mix(Theme.Err, Color.Black, 0.14) : (hover ? Theme.Mix(Theme.Err, Color.White, 0.08) : Theme.Err);
                    fg = Theme.OnDanger;
                    break;
            }
            if (!Enabled)
            {
                if (Kind == BtnKind.Primary || Kind == BtnKind.Danger)
                {
                    bg = Theme.Mix(Theme.Card, Theme.Disabled, 0.18);
                    fg = Theme.Disabled;
                    bd = Color.Empty;
                }
                else
                {
                    bg = (Kind == BtnKind.Ghost || Kind == BtnKind.DangerGhost) ? Color.Empty : Theme.Mix(Theme.Card, Theme.Input, 0.5);
                    bd = (Kind == BtnKind.Ghost || Kind == BtnKind.DangerGhost) ? Theme.Border : Color.Empty;
                    fg = Theme.Disabled;
                }
            }
            if (bg != Color.Empty || bd != Color.Empty)
                Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius, bg, bd, bw);
            Ui.Txt(g, Text, Font, fg, ClientRectangle, Ui.FC);
            if (focus && Focused && Enabled && ShowFocusCues) Ui.FocusRing(g, ClientRectangle, Radius);
        }
    }

    // ============================================================
    // 开关
    // ============================================================
    public class ToggleSwitch : Control
    {
        public bool Checked;
        public event EventHandler CheckedChanged;
        private bool hover, focus;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Size = new Size(44, 26);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { focus = true; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { focus = false; Invalidate(); base.OnLostFocus(e); }

        protected override void OnClick(EventArgs e)
        {
            if (Enabled) ToggleNow();
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                ToggleNow();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void ToggleNow()
        {
            Checked = !Checked;
            Invalidate();
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color track;
            if (Checked) track = hover ? Theme.AccentHover : Theme.Accent;
            else track = hover ? Theme.Mix(Theme.BorderStrong, Theme.Text, 0.12) : Theme.BorderStrong;
            if (!Enabled) track = Theme.Mix(Theme.Card, track, 0.45);
            Ui.FillRound(g, new RectangleF(0, 3, Width - 1, Height - 7), (Height - 7) / 2f, track);
            float k = Height - 10;
            float kx = Checked ? (Width - 5 - k) : 5;
            using (SolidBrush b = new SolidBrush(Enabled ? Color.White : Theme.Mix(Theme.Card, Color.White, 0.7)))
                g.FillEllipse(b, kx, 5, k, k);
            if (focus && Focused && Enabled && ShowFocusCues)
                Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Height / 2f, Color.Empty, Theme.Accent, 1.5f);
        }
    }

    // ============================================================
    // 复选行
    // ============================================================
    public class CheckLine : Control
    {
        public string Title = "";
        public string Desc = "";
        public bool Checked;
        public event EventHandler CheckedChanged;
        private bool hover, focus;

        public CheckLine()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Ui.F(Ui.PBody, FontStyle.Regular);
            Height = 34;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { focus = true; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { focus = false; Invalidate(); base.OnLostFocus(e); }

        protected override void OnClick(EventArgs e)
        {
            if (Enabled) ToggleNow();
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                ToggleNow();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void ToggleNow()
        {
            Checked = !Checked;
            Invalidate();
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (hover && Enabled) Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 8, Theme.Mix(Theme.Card, Theme.Input, 0.7));
            bool hasDesc = !string.IsNullOrEmpty(Desc);
            int bx = 4;
            int by = hasDesc ? 5 : (Height - 18) / 2;
            Color accent = Enabled ? Theme.Accent : Theme.Disabled;
            Color txt = Enabled ? Theme.Text : Theme.Disabled;
            Color muted = Enabled ? Theme.Muted : Theme.Disabled;
            Color boxBd = Enabled ? Theme.BorderStrong : Theme.Mix(Theme.Card, Theme.BorderStrong, 0.45);
            if (Checked)
                Ui.Round(g, bx, by, 18, 18, 5, accent, accent, 1.2f);
            else
                Ui.Round(g, bx, by, 18, 18, 5, Theme.Card, boxBd, 1.5f);
            if (Checked)
            {
                using (Pen p = new Pen(Theme.Dark ? Theme.OnAccent : Color.White, 2f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawLines(p, new PointF[] { new PointF(bx + 4.3f, by + 9f), new PointF(bx + 7.8f, by + 12.4f), new PointF(bx + 13.6f, by + 5.8f) });
                }
            }
            int tx = 32;
            if (hasDesc)
            {
                Ui.Txt(g, Title, Ui.F(Ui.PBody, FontStyle.Regular), txt, new Rectangle(tx, 4, Width - tx - 2, 20), Ui.FL);
                Ui.Txt(g, Desc, Ui.F(Ui.PSmall), muted, new Rectangle(tx, 24, Width - tx - 2, 17), Ui.FL);
            }
            else
            {
                Ui.Txt(g, Title, Ui.F(Ui.PBody, FontStyle.Regular), txt, new Rectangle(tx, 0, Width - tx - 2, Height), Ui.FL);
            }
            if (focus && Focused && Enabled && ShowFocusCues) Ui.FocusRing(g, ClientRectangle, 8);
        }
    }

    // ============================================================
    // 输入框
    // ============================================================
    public class UiInput : Control
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public TextBox Box;
        public bool DigitsOnly = false;
        public bool AllowSeparators = false;
        public bool Invalid = false;
        private bool focused;
        private string placeholder = "";

        public UiInput()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Box = new TextBox();
            Box.BorderStyle = BorderStyle.None;
            Box.Font = Ui.F(Ui.PBody, FontStyle.Regular);
            Box.BackColor = Theme.Input;
            Box.ForeColor = Theme.Text;
            Box.GotFocus += delegate { focused = true; Invalidate(); };
            Box.LostFocus += delegate { focused = false; Invalidate(); };
            Box.HandleCreated += delegate { ApplyPlaceholder(); };
            Box.KeyPress += delegate(object s, KeyPressEventArgs e)
            {
                if (char.IsControl(e.KeyChar)) return;
                if (DigitsOnly && !char.IsDigit(e.KeyChar)) e.Handled = true;
                else if (AllowSeparators && !char.IsDigit(e.KeyChar) && e.KeyChar != ',' && e.KeyChar != '，' && e.KeyChar != ' ') e.Handled = true;
            };
            Controls.Add(Box);
        }

        public bool UsePassword
        {
            get { return Box.UseSystemPasswordChar; }
            set { Box.UseSystemPasswordChar = value; }
        }

        public string Placeholder
        {
            get { return placeholder; }
            set { placeholder = value == null ? "" : value; ApplyPlaceholder(); }
        }

        private void ApplyPlaceholder()
        {
            try
            {
                if (Box != null && Box.IsHandleCreated) SendMessage(Box.Handle, 0x1501, (IntPtr)1, placeholder);
            }
            catch { }
        }

        public string Value
        {
            get { return Box.Text; }
            set { Box.Text = value == null ? "" : value; }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (Box != null)
            {
                Box.Enabled = Enabled;
                Box.BackColor = Enabled ? Theme.Input : Theme.Mix(Theme.Card, Theme.Input, 0.5);
                Box.ForeColor = Enabled ? Theme.Text : Theme.Disabled;
            }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Box == null) return;
            int h = Box.PreferredHeight;
            Box.SetBounds(12, Math.Max(2, (Height - h) / 2), Math.Max(10, Width - 24), h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color bd = !Enabled ? Theme.Border : (Invalid ? Theme.Err : (focused ? Theme.Accent : Theme.BorderStrong));
            float bw = focused || Invalid ? 1.6f : 1.1f;
            Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 8, Enabled ? Theme.Input : Theme.Mix(Theme.Card, Theme.Input, 0.5), bd, bw);
        }
    }

    // ============================================================
    // 下拉选择
    // ============================================================
    public class UiSelect : Control
    {
        public string[] Items = new string[0];
        public int SelectedIndex = 0;
        public event EventHandler SelectedIndexChanged;
        private bool hover, focus, open;

        public UiSelect()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Ui.F(Ui.PBody, FontStyle.Regular);
            Height = 38;
        }

        public void SetItems(string[] items, int selected)
        {
            Items = items == null ? new string[0] : items;
            SelectedIndex = Math.Max(0, Math.Min(Items.Length - 1, selected));
            Invalidate();
        }

        public void SetIndexSilent(int idx)
        {
            if (idx >= 0 && idx < Items.Length) SelectedIndex = idx;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { focus = true; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { focus = false; Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!Enabled) return;
            if (e.Button != MouseButtons.Left) return;
            if (e.X < 0 || e.Y < 0 || e.X > Width || e.Y > Height) return;
            ShowMenu();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || (e.Alt && e.KeyCode == Keys.Down)))
            {
                ShowMenu();
                e.Handled = true;
            }
            else if (Enabled && e.KeyCode == Keys.Down)
            {
                ChangeIndex(1);
                e.Handled = true;
            }
            else if (Enabled && e.KeyCode == Keys.Up)
            {
                ChangeIndex(-1);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void ChangeIndex(int delta)
        {
            if (Items.Length == 0) return;
            int idx = Math.Max(0, Math.Min(Items.Length - 1, SelectedIndex + delta));
            if (idx != SelectedIndex)
            {
                SelectedIndex = idx;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        private void ShowMenu()
        {
            if (open) return;
            open = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Closed += delegate { open = false; try { menu.Dispose(); } catch { } };
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = false;
            menu.Font = Ui.F(Ui.PBody, FontStyle.Regular);
            menu.BackColor = Theme.Card;
            menu.ForeColor = Theme.Text;
            menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
            menu.Padding = new Padding(2, 4, 2, 4);
            for (int i = 0; i < Items.Length; i++)
            {
                int idx = i;
                ToolStripMenuItem it = new ToolStripMenuItem(Items[i] + (i == SelectedIndex ? "   ✓" : ""));
                it.ForeColor = i == SelectedIndex ? Theme.Accent : Theme.Text;
                it.BackColor = Theme.Card;
                it.Padding = new Padding(2, 3, 2, 3);
                it.Click += delegate
                {
                    if (SelectedIndex != idx)
                    {
                        SelectedIndex = idx;
                        Invalidate();
                        if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                    }
                };
                menu.Items.Add(it);
            }
            menu.Show(this, new Point(0, Height + 2));
        }

        private class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color MenuBorder { get { return Theme.BorderStrong; } }
            public override Color MenuItemBorder { get { return Color.Empty; } }
            public override Color MenuItemSelected { get { return Theme.AccentSoft; } }
            public override Color MenuItemSelectedGradientBegin { get { return Theme.AccentSoft; } }
            public override Color MenuItemSelectedGradientEnd { get { return Theme.AccentSoft; } }
            public override Color MenuItemPressedGradientBegin { get { return Theme.AccentSoft; } }
            public override Color MenuItemPressedGradientEnd { get { return Theme.AccentSoft; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
            public override Color SeparatorDark { get { return Theme.Border; } }
            public override Color SeparatorLight { get { return Theme.Border; } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color bd = !Enabled ? Theme.Border : (focus ? Theme.Accent : (hover ? Theme.BorderStrong : Theme.BorderStrong));
            Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 8,
                Enabled ? Theme.Input : Theme.Mix(Theme.Card, Theme.Input, 0.5), bd, focus ? 1.6f : 1.1f);
            string txt = (Items.Length > 0 && SelectedIndex >= 0 && SelectedIndex < Items.Length) ? Items[SelectedIndex] : "";
            Ui.Txt(g, txt, Font, Enabled ? Theme.Text : Theme.Disabled, new Rectangle(12, 0, Width - 42, Height), Ui.FL);
            float cx = Width - 19, cy = Height / 2f;
            using (Pen p = new Pen(Enabled ? Theme.Muted : Theme.Disabled, 1.7f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLines(p, new PointF[] { new PointF(cx - 4.5f, cy - 2.5f), new PointF(cx, cy + 2f), new PointF(cx + 4.5f, cy - 2.5f) });
            }
        }
    }

    // ============================================================
    // 分段选择
    // ============================================================
    public class SegControl : Control
    {
        public string[] Items = new string[0];
        public int SelectedIndex = 0;
        public event EventHandler SelectedChanged;
        private int[] xs = new int[0];
        private int[] ws = new int[0];
        private int hoverIdx = -1;
        private int clickX = -1;
        private bool focus;
        private const int Pad = 3;

        public SegControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Ui.F(Ui.PSmall, FontStyle.Regular);
            Height = 36;
        }

        public void SetItems(string[] items, int selected)
        {
            Items = items == null ? new string[0] : items;
            SelectedIndex = Math.Max(0, Math.Min(Items.Length - 1, selected));
            Recalc();
        }

        private void Recalc()
        {
            xs = new int[Items.Length];
            ws = new int[Items.Length];
            using (Graphics g = CreateGraphics())
            {
                int x = Pad;
                for (int i = 0; i < Items.Length; i++)
                {
                    int w = Ui.Measure(g, Items[i], Ui.F(Ui.PSmall, FontStyle.Regular)).Width + 24;
                    xs[i] = x; ws[i] = w; x += w;
                }
                Width = x + Pad;
            }
            Invalidate();
        }

        private int Hit(int px)
        {
            for (int i = 0; i < Items.Length; i++)
                if (px >= xs[i] && px < xs[i] + ws[i]) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.X);
            if (h != hoverIdx) { hoverIdx = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverIdx = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            clickX = e.Button == MouseButtons.Left ? e.X : -1;
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) clickX = e.X;
            base.OnMouseUp(e);
        }
        protected override void OnGotFocus(EventArgs e) { focus = true; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { focus = false; Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnClick(EventArgs e)
        {
            if (!Enabled) { base.OnClick(e); return; }
            // Use the actual click position instead of Cursor.Position so keyboard,
            // accessibility and programmatic activation never depend on pointer hover.
            int idx = clickX >= 0 ? Hit(clickX) : SelectedIndex;
            clickX = -1;
            Select(idx);
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled)
            {
                if (e.KeyCode == Keys.Left) { Select(SelectedIndex - 1); e.Handled = true; }
                else if (e.KeyCode == Keys.Right) { Select(SelectedIndex + 1); e.Handled = true; }
                else if (e.KeyCode == Keys.Home) { Select(0); e.Handled = true; }
                else if (e.KeyCode == Keys.End) { Select(Items.Length - 1); e.Handled = true; }
            }
            base.OnKeyDown(e);
        }

        private void Select(int idx)
        {
            if (idx < 0 || idx >= Items.Length || idx == SelectedIndex) return;
            SelectedIndex = idx;
            Invalidate();
            if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 8, Enabled ? Theme.Input : Theme.Mix(Theme.Card, Theme.Input, 0.5), Theme.Border, 1f);
            for (int i = 0; i < Items.Length; i++)
            {
                RectangleF r = new RectangleF(xs[i], Pad, ws[i] - 1, Height - Pad * 2 - 1);
                bool sel = (i == SelectedIndex);
                if (sel)
                    Ui.Round(g, r.X, r.Y, r.Width, r.Height, 6, Theme.Card, Theme.BorderStrong, 1f);
                else if (hoverIdx == i && Enabled)
                    Ui.Round(g, r.X, r.Y, r.Width, r.Height, 6, Theme.Mix(Theme.Input, Theme.Card, 0.6), Color.Empty, 0);
                Color fg = !Enabled ? Theme.Disabled : (sel ? Theme.Accent : (hoverIdx == i ? Theme.Text : Theme.Text2));
                Font f = sel ? Ui.F(Ui.PSmall, FontStyle.Bold) : Ui.F(Ui.PSmall, FontStyle.Regular);
                Ui.Txt(g, Items[i], f, fg, new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height), Ui.FC);
            }
            if (focus && Focused && Enabled && ShowFocusCues) Ui.FocusRing(g, ClientRectangle, 8);
        }
    }

    // ============================================================
    // 提示条
    // ============================================================
    public class NoteBar : Control
    {
        public new string Text = "";
        public string Tone = "info";

        public NoteBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Ui.F(Ui.PSmall, FontStyle.Regular);
            Height = 34;
        }

        public void SetTone(string tone) { Tone = tone; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 8, Theme.SoftOf(Tone));
            Color fg = Theme.TextOf(Tone);
            using (SolidBrush b = new SolidBrush(fg)) g.FillEllipse(b, 11, Math.Min(Height / 2f - 3.5f, 17f), 7, 7);
            if (Height >= 46)
                Ui.Txt(g, Text, Font, Theme.Text, new Rectangle(26, 7, Width - 36, Height - 12), Ui.FW);
            else
                Ui.Txt(g, Text, Font, Theme.Text, new Rectangle(26, 0, Width - 34, Height), Ui.FL);
        }
    }

    // ============================================================
    // 侧栏导航项
    // ============================================================
    public class NavItem : Control
    {
        public new string Text = "";
        public string IconKey = "overview";
        public bool Active = false;
        public string Badge = "";
        private bool hover, down, focus;

        public NavItem()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Ui.F(Ui.PBody, FontStyle.Regular);
            Height = 42;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { focus = true; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { focus = false; down = false; Invalidate(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                down = true;
                Invalidate();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                down = false;
                Invalidate();
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
            base.OnKeyUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Active)
                Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 8, Theme.AccentSoft);
            else if (hover || down)
                Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 8, down ? Theme.Mix(Theme.Card, Theme.Text, 0.08) : Theme.Mix(Theme.Card, Theme.Text, 0.045));
            if (Active)
                Ui.FillRound(g, new RectangleF(0, 11, 3, Height - 22), 1.5f, Theme.Accent);
            Color fg = Active ? Theme.Accent : (hover ? Theme.Text : Theme.Text2);
            RectangleF ir = new RectangleF(16, (Height - 18) / 2f, 18, 18);
            Ui.Icon(g, IconKey, ir, fg, 1.7f);
            Font f = Active ? Ui.F(Ui.PBody, FontStyle.Bold) : Font;
            Ui.Txt(g, Text, f, fg, new Rectangle(44, 0, Width - 44 - 30, Height), Ui.FL);
            if (!string.IsNullOrEmpty(Badge))
            {
                int bw = Badge.Length > 0 ? 24 : 0;
                Ui.FillRound(g, new RectangleF(Width - bw - 10, Height / 2f - 9, bw, 18), 9, Active ? Theme.Card : Theme.Input);
                Ui.Txt(g, Badge, Ui.F(Ui.PTiny, FontStyle.Bold), Active ? Theme.Accent : Theme.Muted, new Rectangle(Width - bw - 10, (int)(Height / 2f - 9), bw, 18), Ui.FC);
            }
            if (focus && Focused && ShowFocusCues) Ui.FocusRing(g, ClientRectangle, 8);
        }
    }

    // ============================================================
    // 主题化模态对话框
    // ============================================================
    public class AppDialog : Form
    {
        private string msg;
        private string primaryText, secondaryText, cancelText;
        private BtnKind primaryKind;

        public AppDialog(string title, string message, string primary, BtnKind primaryKind, string secondary, string cancel)
        {
            this.msg = message ?? "";
            this.primaryText = primary;
            this.secondaryText = secondary;
            this.cancelText = cancel;
            this.primaryKind = primaryKind;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            KeyPreview = true;
            BackColor = Theme.Card;
            DoubleBuffered = true;
            Font = Ui.F(Ui.PBody);
            int width = 440;
            int msgW = width - 48;
            Size msgSize;
            using (Graphics g = CreateGraphics())
                msgSize = TextRenderer.MeasureText(g, this.msg, Ui.F(Ui.PBody), new Size(msgW, 1000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            int msgH = Math.Max(24, msgSize.Height + 6);
            int height = 24 + 30 + 14 + msgH + 26 + 38 + 22;

            ClientSize = new Size(width, height);

            Label lTitle = new Label();
            lTitle.Text = title ?? "";
            lTitle.Font = Ui.F(Ui.PSection, FontStyle.Bold);
            lTitle.ForeColor = Theme.Text;
            lTitle.BackColor = Color.Transparent;
            lTitle.UseMnemonic = false;
            lTitle.Bounds = new Rectangle(24, 22, width - 48, 30);
            Controls.Add(lTitle);

            Label lMsg = new Label();
            lMsg.Text = this.msg;
            lMsg.Font = Ui.F(Ui.PBody);
            lMsg.ForeColor = Theme.Text2;
            lMsg.BackColor = Color.Transparent;
            lMsg.UseMnemonic = false;
            lMsg.Bounds = new Rectangle(24, 64, msgW, msgH);
            Controls.Add(lMsg);

            int by = height - 38 - 20;
            int bx = width - 24;
            if (!string.IsNullOrEmpty(cancelText))
            {
                FlatButton bCancel = MakeBtn(cancelText, BtnKind.Ghost);
                bx -= bCancel.Width;
                bCancel.Bounds = new Rectangle(bx, by, bCancel.Width, 38);
                bCancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
                Controls.Add(bCancel);
                bx -= 10;
            }
            if (!string.IsNullOrEmpty(secondaryText))
            {
                FlatButton bSec = MakeBtn(secondaryText, BtnKind.Ghost);
                bx -= bSec.Width;
                bSec.Bounds = new Rectangle(bx, by, bSec.Width, 38);
                bSec.Click += delegate { DialogResult = DialogResult.No; Close(); };
                Controls.Add(bSec);
                bx -= 10;
            }
            if (!string.IsNullOrEmpty(primaryText))
            {
                FlatButton bPri = MakeBtn(primaryText, primaryKind);
                bx -= bPri.Width;
                bPri.Bounds = new Rectangle(bx, by, bPri.Width, 38);
                bPri.Click += delegate { DialogResult = DialogResult.Yes; Close(); };
                Controls.Add(bPri);
            }

            // 拖动标题区域
            lTitle.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    ReleaseCapture();
                    SendMessage(this.Handle, 0xA1, (IntPtr)0x2, IntPtr.Zero);
                }
            };
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private FlatButton MakeBtn(string text, BtnKind kind)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.Kind = kind;
            b.Font = Ui.F(Ui.PBody, FontStyle.Bold);
            b.Height = 38;
            int w;
            using (Graphics g = CreateGraphics())
                w = Math.Max(88, Ui.Measure(g, text, b.Font).Width + 34);
            b.Width = w;
            return b;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Theme.BorderStrong, 1f))
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        public static DialogResult ShowDialog(Form owner, string title, string message, string primary, BtnKind primaryKind, string secondary, string cancel)
        {
            using (AppDialog d = new AppDialog(title, message, primary, primaryKind, secondary, cancel))
            {
                return owner != null ? d.ShowDialog(owner) : d.ShowDialog();
            }
        }

        public static bool Confirm(Form owner, string title, string message, string primary, bool danger)
        {
            return ShowDialog(owner, title, message, primary, danger ? BtnKind.Danger : BtnKind.Primary, null, "取消") == DialogResult.Yes;
        }
    }

    // ============================================================
    // 状态行（圆点 / 旋转指示 + 文本 + 可选副文本）
    // ============================================================
    public class StatusLine : Control
    {
        public new string Text = "";
        public string SubText = "";
        public string Tone = "info";
        public bool Busy = false;
        public int Tick = 0;

        public StatusLine()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Height = 24;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = Busy ? Theme.Accent : Theme.TextOf(Tone);
            float cy = string.IsNullOrEmpty(SubText) ? Height / 2f : 12f;
            if (Busy)
            {
                float ang = (Tick * 36f) % 360f;
                using (Pen p = new Pen(Theme.Accent, 2f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawArc(p, 3, cy - 7f, 14, 14, ang, 110);
                }
            }
            else
            {
                using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, 6, cy - 4f, 8, 8);
            }
            Ui.Txt(g, Text, Ui.F(Ui.PBody, Busy ? FontStyle.Bold : FontStyle.Regular), Busy ? Theme.Text : c, new Rectangle(26, 0, Width - 28, string.IsNullOrEmpty(SubText) ? Height : 24), Ui.FL);
            if (!string.IsNullOrEmpty(SubText))
                Ui.Txt(g, SubText, Ui.F(Ui.PSmall), Theme.Muted, new Rectangle(26, 22, Width - 28, 20), Ui.FL);
        }
    }
}

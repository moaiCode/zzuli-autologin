using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace ZzuliApp
{
    // ============================================================
    // 主题色板（浅色 / 深色）
    // ============================================================
    public static class Theme
    {
        public static bool Dark = false;
        public static Color Panel, Panel2, Panel3, Sidebar, Line, LineStrong;
        public static Color Text, Text2, Muted, Accent, Accent2, AccentSoft;
        public static Color Ok, OkSoft, Warn, WarnSoft, Err, ErrSoft, Info, InfoSoft;

        static Theme() { Set(false); }

        public static Color Mix(Color a, Color b, double t)
        {
            if (t < 0) t = 0; if (t > 1) t = 1;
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
                Panel = Color.FromArgb(0xFF, 0xFF, 0xFF);
                Panel2 = Color.FromArgb(0xF4, 0xF7, 0xFB);
                Panel3 = Color.FromArgb(0xED, 0xF1, 0xF7);
                Sidebar = Color.FromArgb(0xFA, 0xFB, 0xFD);
                Line = Color.FromArgb(0xE2, 0xE8, 0xF0);
                LineStrong = Color.FromArgb(0xC9, 0xD3, 0xE0);
                Text = Color.FromArgb(0x0F, 0x17, 0x2A);
                Text2 = Color.FromArgb(0x47, 0x55, 0x69);
                Muted = Color.FromArgb(0x7C, 0x87, 0x98);
                Accent = Color.FromArgb(0x1F, 0x6F, 0xEB);
                Accent2 = Color.FromArgb(0x0B, 0x55, 0xC4);
                Ok = Color.FromArgb(0x12, 0x94, 0x52);
                Warn = Color.FromArgb(0xC2, 0x71, 0x0A);
                Err = Color.FromArgb(0xD9, 0x2D, 0x2D);
                Info = Color.FromArgb(0x2B, 0x6C, 0xB0);
            }
            else
            {
                Panel = Color.FromArgb(0x12, 0x1A, 0x24);
                Panel2 = Color.FromArgb(0x0D, 0x14, 0x1D);
                Panel3 = Color.FromArgb(0x1B, 0x26, 0x33);
                Sidebar = Color.FromArgb(0x0D, 0x14, 0x1D);
                Line = Color.FromArgb(0x20, 0x2C, 0x3B);
                LineStrong = Color.FromArgb(0x2E, 0x3D, 0x50);
                Text = Color.FromArgb(0xE9, 0xEF, 0xF7);
                Text2 = Color.FromArgb(0xB4, 0xC1, 0xD1);
                Muted = Color.FromArgb(0x7F, 0x8E, 0xA2);
                Accent = Color.FromArgb(0x4D, 0x94, 0xFF);
                Accent2 = Color.FromArgb(0x7F, 0xB3, 0xFF);
                Ok = Color.FromArgb(0x34, 0xD3, 0x99);
                Warn = Color.FromArgb(0xFB, 0xBF, 0x24);
                Err = Color.FromArgb(0xF8, 0x71, 0x71);
                Info = Color.FromArgb(0x7C, 0xC0, 0xFF);
            }
            AccentSoft = Mix(Panel, Accent, dark ? 0.20 : 0.12);
            OkSoft = Mix(Panel, Ok, dark ? 0.15 : 0.14);
            WarnSoft = Mix(Panel, Warn, dark ? 0.16 : 0.15);
            ErrSoft = Mix(Panel, Err, dark ? 0.16 : 0.11);
            InfoSoft = Mix(Panel, Info, dark ? 0.17 : 0.13);
        }
    }

    // ============================================================
    // 绘图/测量小工具
    // ============================================================
    public static class Ui
    {
        public const TextFormatFlags FL = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags FC = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags FR = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags FW = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private static readonly Dictionary<string, Font> fontCache = new Dictionary<string, Font>();

        // 字体全局缓存：避免自绘反复创建 Font 造成 GDI 句柄泄漏（长时间后台运行必需）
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
            using (GraphicsPath p = RoundPath(r, rad)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Round(Graphics g, float x, float y, float w, float h, float rad, Color fill, Color border, float bw)
        {
            RectangleF r = new RectangleF(x, y, w, h);
            GraphicsPath p = RoundPath(r, rad);
            try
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
            finally { p.Dispose(); }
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
    }

    // 双缓冲面板：切换页面时避免整块背景先擦除再重绘造成的闪烁
    public class SoftPanel : Panel
    {
        public SoftPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            UpdateStyles();
        }
    }

    // ============================================================
    // 通用自绘容器：圆角卡片 + 自定义绘制内容
    // ============================================================
    public class DrawBox : Control
    {
        public Color Fill = Color.Empty;
        public Color Border = Color.Empty;
        public float BorderWidth = 1f;
        public int Radius = 14;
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
    // 按钮（自绘）
    // ============================================================
    public enum BtnKind { Primary, Ghost, Subtle, DangerGhost }

    public class FlatButton : Control
    {
        public BtnKind Kind = BtnKind.Primary;
        public int Radius = 10;
        private bool hover, down;

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = Ui.F(9.5F, FontStyle.Bold);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color bg = Color.Empty, bd = Color.Empty, fg = Theme.Text;
            float bw = 1.2f;
            switch (Kind)
            {
                case BtnKind.Primary:
                    bg = hover ? Theme.Mix(Theme.Accent, Color.White, 0.10) : Theme.Accent;
                    if (down) bg = Theme.Mix(Theme.Accent, Color.Black, 0.10);
                    fg = Color.White; bd = Color.Empty;
                    break;
                case BtnKind.Ghost:
                    bg = hover ? Theme.AccentSoft : Color.Empty;
                    bd = hover ? Theme.Accent : Theme.LineStrong;
                    fg = hover ? Theme.Accent : Theme.Text2;
                    break;
                case BtnKind.Subtle:
                    bg = hover ? Theme.Mix(Theme.Panel3, Theme.Text, 0.06) : Theme.Panel3;
                    bd = Color.Empty; fg = hover ? Theme.Text : Theme.Text2;
                    break;
                case BtnKind.DangerGhost:
                    bg = hover ? Theme.ErrSoft : Color.Empty;
                    bd = hover ? Theme.Err : Theme.LineStrong;
                    fg = Theme.Err;
                    break;
            }
            if (!Enabled)
            {
                // 禁用态：浅色底 + 明确可读的灰色文字（主按钮禁用时也保持可辨认）
                if (Kind == BtnKind.Primary)
                {
                    bg = Theme.Mix(Theme.Panel, Theme.Accent, 0.20);
                    fg = Theme.Muted;
                }
                else
                {
                    bg = (bg == Color.Empty) ? Color.Empty : Theme.Mix(Theme.Panel, bg, 0.40);
                    bd = (bd == Color.Empty) ? Color.Empty : Theme.Mix(Theme.Panel, bd, 0.45);
                    fg = Theme.Muted;
                }
            }
            if (bg != Color.Empty || bd != Color.Empty)
                Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius, bg, bd, bw);
            Ui.Txt(g, Text, Font, fg, ClientRectangle, Ui.FC);
        }
    }

    // ============================================================
    // 开关
    // ============================================================
    public class ToggleSwitch : Control
    {
        public bool Checked;
        public event EventHandler CheckedChanged;
        private bool hover;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(44, 26);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e)
        {
            if (Enabled)
            {
                Checked = !Checked;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color track = Checked ? (hover ? Theme.Mix(Theme.Accent, Color.White, 0.08) : Theme.Accent) : (hover ? Theme.Mix(Theme.LineStrong, Theme.Text, 0.12) : Theme.LineStrong);
            if (!Enabled) track = Theme.Mix(Theme.Panel, track, 0.5);
            Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f, track);
            float k = Height - 6;
            float kx = Checked ? (Width - 3 - k) : 3;
            using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, kx, 3, k, k);
        }
    }

    // ============================================================
    // 带说明的复选行（通知事件等）
    // ============================================================
    public class CheckLine : Control
    {
        public string Title = "";
        public string Desc = "";
        public bool Checked;
        public event EventHandler CheckedChanged;
        private bool hover;

        public CheckLine()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = Ui.F(9.5F, FontStyle.Bold);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e)
        {
            if (Enabled)
            {
                Checked = !Checked;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (hover && Enabled) Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 8, Theme.Panel2);
            float a = Enabled ? 1f : 0.45f;
            Color cText = Theme.Mix(Theme.Panel, Theme.Text, a);
            Color cMuted = Theme.Mix(Theme.Panel, Theme.Muted, a);
            Color cBoxBd = Theme.Mix(Theme.Panel, Theme.LineStrong, a);
            Color cBoxBg = Theme.Mix(Theme.Panel, Theme.Panel, a);
            Color cAccent = Theme.Mix(Theme.Panel, Theme.Accent, a);
            int bx = 4, by = Desc.Length > 0 ? 12 : (Height - 18) / 2;
            if (Checked)
                Ui.Round(g, bx, by, 18, 18, 5, cAccent, cAccent, 1.5f);
            else
                Ui.Round(g, bx, by, 18, 18, 5, Theme.Panel, cBoxBd, 1.5f);
            if (Checked)
            {
                using (Pen p = new Pen(Color.White, 2f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawLines(p, new PointF[] { new PointF(bx + 4.5f, by + 9f), new PointF(bx + 8f, by + 12.5f), new PointF(bx + 13.5f, by + 6f) });
                }
            }
            int tx = 30;
            if (Desc.Length > 0)
            {
                Ui.Txt(g, Title, Ui.F(9.5F, FontStyle.Bold), cText, new Rectangle(tx, 6, Width - tx - 2, 18), Ui.FL);
                Ui.Txt(g, Desc, Ui.F(8.5F), cMuted, new Rectangle(tx, 23, Width - tx - 2, 16), Ui.FL);
            }
            else
            {
                Ui.Txt(g, Title, Ui.F(9.25F), cText, new Rectangle(tx, 0, Width - tx - 2, Height), Ui.FL);
            }
        }
    }

    // ============================================================
    // 输入框（圆角外框 + 内嵌 TextBox）
    // ============================================================
    public class UiInput : Control
    {
        public TextBox Box;
        public bool DigitsOnly = false;
        private bool focused;

        public UiInput()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Box = new TextBox();
            Box.BorderStyle = BorderStyle.None;
            Box.Font = Ui.F(10F, FontStyle.Regular);
            Box.BackColor = Theme.Panel2;
            Box.ForeColor = Theme.Text;
            Box.GotFocus += delegate { focused = true; Invalidate(); };
            Box.LostFocus += delegate { focused = false; Invalidate(); };
            Box.KeyPress += delegate(object s, KeyPressEventArgs e)
            {
                if (DigitsOnly && !char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
            };
            Controls.Add(Box);
        }

        public bool UsePassword
        {
            get { return Box.UseSystemPasswordChar; }
            set { Box.UseSystemPasswordChar = value; }
        }

        public string Value
        {
            get { return Box.Text; }
            set { Box.Text = value == null ? "" : value; }
        }

        public void ApplyTheme()
        {
            Box.BackColor = Theme.Panel2;
            Box.ForeColor = Theme.Text;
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
            Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 10, Theme.Panel2, focused ? Theme.Accent : Theme.Line, focused ? 1.8f : 1.2f);
        }
    }

    // ============================================================
    // 下拉选择（自绘 + ContextMenuStrip）
    // ============================================================
    public class UiSelect : Control
    {
        public string[] Items = new string[0];
        public int SelectedIndex = 0;
        public event EventHandler SelectedIndexChanged;
        private bool hover;

        public UiSelect()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = Ui.F(10F, FontStyle.Regular);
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

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!Enabled) return;
            if (e.Button != MouseButtons.Left) return;
            if (e.X < 0 || e.Y < 0 || e.X > Width || e.Y > Height) return;
            ShowMenu();
        }

        private void ShowMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = false;
            menu.Font = Ui.F(9.5F, FontStyle.Regular);
            menu.BackColor = Theme.Panel;
            menu.ForeColor = Theme.Text;
            menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
            menu.Padding = new Padding(2, 4, 2, 4);
            for (int i = 0; i < Items.Length; i++)
            {
                int idx = i;
                ToolStripMenuItem it = new ToolStripMenuItem(Items[i] + (i == SelectedIndex ? "   ✓" : ""));
                it.ForeColor = i == SelectedIndex ? Theme.Accent : Theme.Text;
                it.BackColor = Theme.Panel;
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
            public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
            public override Color MenuBorder { get { return Theme.LineStrong; } }
            public override Color MenuItemBorder { get { return Color.Empty; } }
            public override Color MenuItemSelected { get { return Theme.AccentSoft; } }
            public override Color MenuItemSelectedGradientBegin { get { return Theme.AccentSoft; } }
            public override Color MenuItemSelectedGradientEnd { get { return Theme.AccentSoft; } }
            public override Color MenuItemPressedGradientBegin { get { return Theme.AccentSoft; } }
            public override Color MenuItemPressedGradientEnd { get { return Theme.AccentSoft; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
            public override Color SeparatorDark { get { return Theme.Line; } }
            public override Color SeparatorLight { get { return Theme.Line; } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color bd = !Enabled ? Theme.Line : (hover ? Theme.Accent : Theme.Line);
            Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 10, Theme.Panel2, bd, 1.2f);
            string txt = (Items.Length > 0 && SelectedIndex >= 0 && SelectedIndex < Items.Length) ? Items[SelectedIndex] : "";
            Ui.Txt(g, txt, Font, Enabled ? Theme.Text : Theme.Muted, new Rectangle(12, 0, Width - 40, Height), Ui.FL);
            // 下拉箭头
            float cx = Width - 18, cy = Height / 2f;
            using (Pen p = new Pen(Enabled ? Theme.Muted : Theme.LineStrong, 1.8f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLines(p, new PointF[] { new PointF(cx - 4.5f, cy - 2.5f), new PointF(cx, cy + 2f), new PointF(cx + 4.5f, cy - 2.5f) });
            }
        }
    }

    // ============================================================
    // 分段选择器（浅色 / 深色 / 跟随系统）
    // ============================================================
    public class SegControl : Control
    {
        public string[] Items = new string[0];
        public int SelectedIndex = 0;
        public event EventHandler SelectedChanged;
        private int[] xs = new int[0];
        private int[] ws = new int[0];
        private int hoverIdx = -1;
        private const int Pad = 3;

        public SegControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = Ui.F(8.5F, FontStyle.Regular);
            Height = 30;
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
                    int w = Ui.Measure(g, Items[i], Font).Width + 20;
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

        protected override void OnClick(EventArgs e)
        {
            Point p = PointToClient(Cursor.Position);
            int idx = Hit(p.X);
            if (idx >= 0 && idx != SelectedIndex)
            {
                SelectedIndex = idx;
                Invalidate();
                if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
            }
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.Round(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 10, Theme.Panel3, Color.Empty, 0);
            for (int i = 0; i < Items.Length; i++)
            {
                RectangleF r = new RectangleF(xs[i], Pad, ws[i] - 1, Height - Pad * 2 - 1);
                if (i == SelectedIndex)
                    Ui.Round(g, r.X, r.Y, r.Width, r.Height, 8, Theme.Panel, Theme.Line, 1f);
                Color fg = i == SelectedIndex ? Theme.Text : (i == hoverIdx ? Theme.Text : Theme.Text2);
                Font f = i == SelectedIndex ? Ui.F(8.5F, FontStyle.Bold) : Font;
                Ui.Txt(g, Items[i], f, fg, new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height), Ui.FC);
            }
        }
    }

    // ============================================================
    // 延迟条形行（概览页延迟测试）
    // ============================================================
    public class BarRow : Control
    {
        public string Label = "";
        public string ValueText = "--";
        public double Ratio = 0; // 0..1

        public BarRow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Ui.F(9F, FontStyle.Regular);
            Height = 22;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.Txt(g, Label, Font, Theme.Text2, new Rectangle(0, 0, 72, Height), Ui.FL);
            int bx = 74, bw = Math.Max(20, Width - 74 - 58);
            Ui.FillRound(g, new RectangleF(bx, Height / 2f - 3, bw, 6), 3, Theme.Panel3);
            double r = Math.Max(0, Math.Min(1, Ratio));
            if (r > 0.02)
                Ui.FillRound(g, new RectangleF(bx, Height / 2f - 3, (float)(bw * r), 6), 3, Theme.Mix(Theme.Accent, Theme.Ok, 0.35));
            Ui.Txt(g, ValueText, Ui.F(9F, FontStyle.Bold), Theme.Text, new Rectangle(Width - 56, 0, 56, Height), Ui.FR);
        }
    }

    // ============================================================
    // 提示条（绿 / 黄 / 蓝 / 红）
    // ============================================================
    public class NoteBar : Control
    {
        public string Text = "";
        public string Tone = "info"; // ok | warn | info | err

        public NoteBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Ui.F(8.5F, FontStyle.Regular);
            Height = 34;
        }

        public void SetTone(string tone) { Tone = tone; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color bg, fg;
            if (Tone == "ok") { bg = Theme.OkSoft; fg = Theme.Ok; }
            else if (Tone == "warn") { bg = Theme.WarnSoft; fg = Theme.Warn; }
            else if (Tone == "err") { bg = Theme.ErrSoft; fg = Theme.Err; }
            else { bg = Theme.InfoSoft; fg = Theme.Info; }
            Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 9, bg);
            using (SolidBrush b = new SolidBrush(fg)) g.FillEllipse(b, 11, Math.Min(Height / 2f - 3.5f, 17f), 7, 7);
            if (Height >= 46)
                Ui.Txt(g, Text, Font, Theme.Text, new Rectangle(26, 8, Width - 36, Height - 14), Ui.FW);
            else
                Ui.Txt(g, Text, Font, Theme.Text, new Rectangle(26, 0, Width - 34, Height), Ui.FL);
        }
    }

    // ============================================================
    // 侧栏导航项
    // ============================================================
    public class NavItem : Control
    {
        public string Text = "";
        public bool Active = false;
        public string Badge = "";
        private bool hover;

        public NavItem()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = Ui.F(9.5F, FontStyle.Regular);
            Height = 38;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Active) Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 10, Theme.AccentSoft);
            else if (hover) Ui.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), 10, Theme.Panel3);
            Color fg = Active ? Theme.Accent : (hover ? Theme.Text : Theme.Text2);
            Font f = Active ? Ui.F(9.5F, FontStyle.Bold) : Font;
            // 左侧小竖条标记
            if (Active)
            {
                using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, 10, Height / 2f - 3, 6, 6);
                Ui.Txt(g, Text, f, fg, new Rectangle(26, 0, Width - 30, Height), Ui.FL);
            }
            else
            {
                Ui.Txt(g, Text, f, fg, new Rectangle(26, 0, Width - 30, Height), Ui.FL);
            }
            if (!string.IsNullOrEmpty(Badge))
            {
                int bw = Badge.Length > 0 ? 24 : 0;
                Ui.FillRound(g, new RectangleF(Width - bw - 8, Height / 2f - 9, bw, 18), 9, Theme.Panel3);
                Ui.Txt(g, Badge, Ui.F(7.5F, FontStyle.Bold), Theme.Muted, new Rectangle(Width - bw - 8, Height / 2 - 9, bw, 18), Ui.FC);
            }
        }
    }
}
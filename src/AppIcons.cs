using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace ZzuliApp
{
    public static class AppIcons
    {
        private static Icon _main;
        private static Icon _online, _busy, _offline;

        public static Icon Main
        {
            get { Ensure(); return _main; }
        }

        private static Bitmap _mainBmp;
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int istepIfAniCur, IntPtr hbrFlickerFreeDraw, int diFlags);

        // 界面里绘制校徽用的位图（懒加载并缓存）。用 DrawIconEx 直接渲染，
        // 避免 Icon.ToBitmap 在部分 PNG 压缩图标上抛 ArgumentOutOfRangeException。
        public static Bitmap MainBitmap
        {
            get
            {
                if (_mainBmp != null) return _mainBmp;
                try
                {
                    Ensure();
                    if (_main == null) return null;
                    Bitmap bmp = new Bitmap(48, 48, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        IntPtr hdc = g.GetHdc();
                        try { DrawIconEx(hdc, 0, 0, _main.Handle, 48, 48, 0, IntPtr.Zero, 3); }
                        finally { g.ReleaseHdc(hdc); }
                    }
                    _mainBmp = bmp;
                }
                catch (Exception ex) { Logger.Log("MainBitmap err: " + ex.GetType().Name + ": " + ex.Message); }
                return _mainBmp;
            }
        }

        public static Icon ForState(string state)
        {
            Ensure();
            switch (state)
            {
                case "online": return _online ?? _main;
                case "busy":
                case "uncertain": return _busy ?? _main;
                case "offline": return _offline ?? _main;
                default: return _main;
            }
        }

        private static void Ensure()
        {
            if (_main != null) return;
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                Stream ico = asm.GetManifestResourceStream("ZzuliApp.app.ico");
                if (ico != null)
                {
                    _main = new Icon(ico);
                    // tinted state icons: overlay a status-colored badge on the base bitmap
                    _online = BuildStateIcon(_main, Color.FromArgb(0x2E, 0x7D, 0x32));
                    _busy = BuildStateIcon(_main, Color.FromArgb(0xE6, 0x8A, 0x00));
                    _offline = BuildStateIcon(_main, Color.FromArgb(0xC6, 0x28, 0x28));
                }
            }
            catch { }
            if (_main == null) _main = SystemIcons.Application;
            if (_online == null) _online = _main;
            if (_busy == null) _busy = _main;
            if (_offline == null) _offline = _main;
        }

        // Draw the base icon on a 32x32 bitmap and put a small status dot at bottom-right.
        private static Icon BuildStateIcon(Icon baseIcon, Color badge)
        {
            try
            {
                int size = 32;
                Bitmap bmp = new Bitmap(size, size);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    using (Bitmap baseBmp = baseIcon.ToBitmap())
                        g.DrawImage(baseBmp, 0, 0, size, size);
                    int d = 11;
                    int x = size - d - 2;
                    int y = size - d - 2;
                    using (SolidBrush br = new SolidBrush(badge))
                        g.FillEllipse(br, x, y, d, d);
                    using (Pen p = new Pen(Color.White, 1.5f))
                        g.DrawEllipse(p, x, y, d, d);
                }
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    ms.Position = 0;
                    return new Icon(ms, size, size);
                }
            }
            catch { return baseIcon; }
        }
    }
}

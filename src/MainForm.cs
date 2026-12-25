using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ZzuliApp
{
    // 新版界面：登录引导页 + 左栏五页（概览 / 账号与网络 / 通知 / 网络诊断 / 高级设置）
    public class MainForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        private AppConfig cfg;
        private DaemonEngine daemon;
        private NotifyIcon tray;
        private Panel bodyHost;
        private Panel content;
        // 左侧导航项（主界面框架建好后常驻，切换页面时只更新选中态，不重建）
        private List<NavItem> navItems = new List<NavItem>();
        private List<string> navItemKeys = new List<string>();
        private Label sideFoot1;
        // 页面缓存：每个导航页一个独立容器，首次进入时创建，之后切换只是显示/隐藏，避免每次重建+销毁的卡顿与闪烁
        private Dictionary<string, SoftPanel> pageCache = new Dictionary<string, SoftPanel>();
        private SoftPanel pageHost = null;      // 当前正在构建的目标页容器（MakeCard/Ov/Lbl 都往它里面加）
        private Label ovUpdated = null;         // 概览页「最近检测」小字（仅时间变化时就地刷新）

        private string view = "login"; // login | main
        private string nav = "overview";

        // 登录引导页状态
        private string wUser = "", wPass = "", wMode = "auto", wSuffix = "@zzulis";
        private bool wShowPass = false, wKeep = true, wBusy = false;
        private string wMsg = "", wSub = "", wErr = "";

        // 概览页延迟测试
        private int pingGw = -1, pingPortal = -1, pingWeb = -1;
        private bool pingBusy = false;
        private List<BarRow> pingRows = new List<BarRow>();
        private FlatButton btnPing;

        // 诊断页
        private List<DiagRow> diagRows = new List<DiagRow>();
        private bool diagRunning = false;
        private int diagPct = 0;
        private string lastDiagSummary = "未测试";
        private DrawBox diagCard;
        private FlatButton btnDiag;
        // 网络诊断运行期间的动画定时器（旋转圆弧 / 流光进度条 / 动态省略号）
        private System.Windows.Forms.Timer diagAnimTimer;
        private int diagAnimTick = 0;
        private DrawBox miniBox;
        private AppStatus miniSnap = new AppStatus();
        // 定时从 status.json 同步状态的兜底定时器（防止构造期/句柄未建时错过 StatusChanged 事件）
        private System.Windows.Forms.Timer uiSyncTimer;
        private string lastStatusSig = "";

        private static readonly string[] ModeLabels = new string[] { "自动（优先有线 · 推荐）", "有线（网线）", "无线 WiFi（zzuli-student）" };
        private static readonly string[] ModeValues = new string[] { "auto", "wired", "wireless" };
        private static readonly string[] OpLabels = new string[] { "校园网", "中国移动", "中国联通", "中国电信", "校园单宽" };
        private static readonly string[] OpSuffix = new string[] { "@zzulis", "@cmcc", "@unicom", "@telecom", "@other" };
        private static readonly string[] NavKeys = new string[] { "overview", "account", "notify", "diag", "advanced" };
        private static readonly string[] NavLabels = new string[] { "概览", "账号与网络", "通知", "网络诊断", "高级设置" };

        public MainForm(AppConfig config, DaemonEngine engine)
        {
            cfg = config;
            daemon = engine;
            Theme.Set(ResolveThemeFromCfg(cfg));

            Text = "校园网自动登录 · ZZULI AutoLogin";
            Icon = AppIcons.Main;
            Font = Ui.F(9.5F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            // 默认尺寸 1040x720，但不超过当前屏幕工作区（高 DPI / 小屏笔记本上自动收缩）
            Rectangle wa;
            try { wa = Screen.PrimaryScreen.WorkingArea; } catch { wa = new Rectangle(0, 0, 1366, 768); }
            int ww = Math.Min(1040, Math.Max(780, wa.Width - 40));
            int wh = Math.Min(720, Math.Max(560, wa.Height - 50));
            ClientSize = new Size(ww, wh);
            MinimumSize = new Size(Math.Min(900, ww + 16), Math.Min(620, wh + 39));
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            wUser = cfg.username;
            wPass = cfg.password;
            wMode = cfg.netMode;
            if (wMode != "wired" && wMode != "wireless") wMode = "auto";
            wSuffix = cfg.accountSuffix;
            wKeep = cfg.keepAlive;

            InitTray();

            // 顶部那一整行（校徽 + 名称 + 主题切换）已整体移除，窗口内容区从标题栏下方直接开始
            bodyHost = new Panel();
            bodyHost.BackColor = Theme.Panel;
            Controls.Add(bodyHost);
            LayoutRoot();

            view = cfg.HasAccount() ? "main" : "login";
            nav = "overview";

            ShowCurrentView();

            this.Resize += delegate { LayoutRoot(); };
            this.ResizeEnd += delegate
            {
                if (view == "login") ShowLogin(); else ShowMain();
            };
            this.FormClosing += MainForm_FormClosing;
            this.HandleCreated += delegate { ApplyTitleBarTheme(); };
            this.Shown += delegate { ApplyTitleBarTheme(); SyncStatusFromDisk(); };
            daemon.StatusChanged += OnDaemonStatusChanged;

            // 兜底：每 2 秒对比一次 status.json，有变化就刷新界面。
            // 启动阶段（窗体构造中、句柄尚未创建时）守护线程写下的新状态不会通过事件到达，
            // 没有这个轮询界面就可能一直停在「正在连接…」。
            // 注意：这里不要把 lastStatusSig 初始化成磁盘上的当前值。窗体构造时页面上显示的
            // 是「守护进程已启动」的忙碌快照，而守护线程可能已经写成「在线」；若提前对齐签名，
            // 轮询会认为「没变化」而永不刷新，界面就会一直停在「正在连接…」。
            // 留空则首轮轮询（2 秒内）必定重建一次页面，与磁盘状态对齐。
            uiSyncTimer = new System.Windows.Forms.Timer();
            uiSyncTimer.Interval = 2000;
            uiSyncTimer.Tick += delegate { SyncStatusFromDisk(); };
            uiSyncTimer.Start();
        }

        // ============================================================
        // 主题
        // ============================================================
        private static bool ResolveThemeFromCfg(AppConfig c)
        {
            if (c.theme == "light") return false;
            if (c.theme == "dark") return true;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) == 0;
                    }
                }
            }
            catch { }
            return false;
        }

        private void ApplyTitleBarTheme()
        {
            try
            {
                if (!IsHandleCreated) return;
                int v = Theme.Dark ? 1 : 0;
                int ret = DwmSetWindowAttribute(this.Handle, 20, ref v, 4);
                if (ret != 0) DwmSetWindowAttribute(this.Handle, 19, ref v, 4);
            }
            catch { }
        }

        private void RebuildAll()
        {
            this.BackColor = Theme.Panel;
            this.ForeColor = Theme.Text;
            // 主题色在控件创建时已固化到各控件里，切主题后整块重建
            ClearControls(bodyHost);
            content = null;
            pageCache.Clear();
            pageHost = null;
            ovUpdated = null;
            miniBox = null;
            diagCard = null;
            btnDiag = null;
            btnPing = null;
            pingRows.Clear();
            navItems.Clear();
            navItemKeys.Clear();
            sideFoot1 = null;
            ShowCurrentView();
        }

        private static void ClearControls(Control parent)
        {
            int n = parent.Controls.Count;
            if (n == 0) return;
            // 先一次性摘除全部子控件（避免逐个 RemoveAt 反复触发布局/滚动条计算），再统一释放
            Control[] arr = new Control[n];
            parent.Controls.CopyTo(arr, 0);
            parent.Controls.Clear();
            for (int i = 0; i < arr.Length; i++) { try { arr[i].Dispose(); } catch { } }
        }

        private void LayoutRoot()
        {
            if (bodyHost == null) return;
            // 顶部那一整行（校徽 + 名称 + 主题切换）已整体移除：
            // 校徽和名称在左侧导航栏顶部已有，不重复显示；主题切换移到了「高级设置 → 外观主题」。
            bodyHost.Bounds = new Rectangle(0, 0, Math.Max(200, ClientSize.Width), Math.Max(100, ClientSize.Height));
        }

        private Label MkLabel(string text, Font f, Color c)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = f;
            l.ForeColor = c;
            l.BackColor = Color.Transparent;
            l.AutoSize = true;
            l.UseMnemonic = false;
            return l;
        }

        // ============================================================
        // 视图切换
        // ============================================================
        private void ShowCurrentView()
        {
            if (view == "login") ShowLogin(); else ShowMain();
        }

        private void ShowLogin()
        {
            bodyHost.SuspendLayout();
            ClearControls(bodyHost);
            content = null;
            pageCache.Clear();
            pageHost = null;
            ovUpdated = null;
            miniBox = null;
            diagCard = null;
            btnDiag = null;
            pingRows.Clear();
            btnPing = null;
            navItems.Clear();
            navItemKeys.Clear();
            sideFoot1 = null;
            BuildLoginView();
            bodyHost.ResumeLayout();
        }

        private void ShowMain()
        {
            bool needFrame = content == null || content.IsDisposed || content.Parent == null;
            if (needFrame)
            {
                bodyHost.SuspendLayout();
                ClearControls(bodyHost);
                content = null;
                pageCache.Clear();
                pageHost = null;
                ovUpdated = null;
                miniBox = null;
                diagCard = null;
                btnDiag = null;
                btnPing = null;
                pingRows.Clear();
                navItems.Clear();
                navItemKeys.Clear();
                sideFoot1 = null;
                BuildMainView();
                bodyHost.ResumeLayout(true);
                SwitchPage(true);
            }
            else
            {
                // 配置/尺寸可能变了：刷新当前页（强制重建），其它缓存页作废（切过去时再重建）
                DropPageCache(nav);
                SwitchPage(true);
            }
        }

        // 丢弃页面缓存（keepKey 指定的页保留）
        private void DropPageCache(string keepKey)
        {
            List<string> keys = new List<string>(pageCache.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                if (keepKey != null && keys[i] == keepKey) continue;
                SoftPanel p = pageCache[keys[i]];
                pageCache.Remove(keys[i]);
                if (p != null)
                {
                    try { if (content != null && !content.IsDisposed) content.Controls.Remove(p); } catch { }
                    try { p.Dispose(); } catch { }
                }
            }
        }

        private SoftPanel NewPageHost()
        {
            SoftPanel pg = new SoftPanel();
            pg.BackColor = Theme.Panel;
            pg.AutoScroll = true;
            pg.Bounds = new Rectangle(0, 0, Math.Max(200, content.ClientSize.Width), Math.Max(100, content.ClientSize.Height));
            pg.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            return pg;
        }

        private SoftPanel GetOrBuildPage(string key, bool force)
        {
            SoftPanel pg = null;
            if (!force && pageCache.TryGetValue(key, out pg) && pg != null && !pg.IsDisposed && pg.Parent == content) return pg;
            if (pageCache.TryGetValue(key, out pg) && pg != null)
            {
                pageCache.Remove(key);
                try { if (content != null && !content.IsDisposed) content.Controls.Remove(pg); } catch { }
                try { pg.Dispose(); } catch { }
            }
            pg = NewPageHost();
            content.Controls.Add(pg);
            pageHost = pg;
            try { BuildPageForKey(key); }
            catch (Exception ex) { try { Logger.Log("ui exception: build page " + key + ": " + ex.Message); } catch { } }
            pageHost = null;
            pageCache[key] = pg;
            return pg;
        }

        private void BuildPageForKey(string key)
        {
            if (key == "account") BuildAccountPage();
            else if (key == "notify") BuildNotifyPage();
            else if (key == "diag") BuildDiagPage();
            else if (key == "advanced") BuildAdvancedPage();
            else BuildOverviewPage();
        }

        // 只刷新右侧页面：缓存命中时只是切换显示（毫秒级）；未命中/强制时才重建该页
        private void SwitchPage()
        {
            SwitchPage(false);
        }

        private void SwitchPage(bool force)
        {
            if (content == null || content.IsDisposed || content.Parent == null) { ShowMain(); return; }
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            SyncSidebarState();
            long t1 = sw.ElapsedMilliseconds;

            SoftPanel cachedPg;
            bool cached = !force && pageCache.TryGetValue(nav, out cachedPg) && cachedPg != null && !cachedPg.IsDisposed && cachedPg.Parent == content;

            bool wasVisible = content.Visible;
            if (wasVisible && !cached) { try { content.Visible = false; } catch { } }
            SoftPanel pg = GetOrBuildPage(nav, force);
            long t2 = sw.ElapsedMilliseconds;

            for (int i = 0; i < content.Controls.Count; i++)
            {
                Control c = content.Controls[i];
                bool on = (c == pg);
                if (c.Visible != on) c.Visible = on;
            }
            try { pg.BringToFront(); } catch { }
            if (wasVisible && !cached) { try { content.Visible = true; } catch { } }
            pg.Invalidate(true);
            long t3 = sw.ElapsedMilliseconds;
            if (!cached || (t3 - t2) >= 150) Logger.Log("ui: page '" + nav + "' cached=" + cached + " build=" + (t2 - t1) + " show=" + (t3 - t2) + " ms");
        }

        // 同步左侧导航选中态 / 通知角标 / 底部守护文案（轻量，仅失效重绘）
        private void SyncSidebarState()
        {
            for (int i = 0; i < navItems.Count; i++)
            {
                NavItem it = navItems[i];
                if (it == null || it.IsDisposed) continue;
                string key = (i < navItemKeys.Count) ? navItemKeys[i] : "";
                it.Active = (nav == key);
                it.Badge = (key == "notify" && !cfg.notifyEnabled) ? "关" : "";
                it.Invalidate();
            }
            if (sideFoot1 != null && !sideFoot1.IsDisposed)
            {
                sideFoot1.Text = cfg.keepAlive ? "后台守护：保持连接" : "后台守护：随软件退出";
                sideFoot1.ForeColor = cfg.keepAlive ? Theme.Muted : Theme.Warn;
            }
            if (miniBox != null && !miniBox.IsDisposed) miniBox.Invalidate();
        }

        // ============================================================
        // 登录引导页
        // ============================================================
        private void BuildLoginView()
        {
            int bw = Math.Min(440, Math.Max(330, bodyHost.Width * 42 / 100));
            int bh = Math.Max(200, bodyHost.Height);

            DrawBox brand = new DrawBox();
            brand.Fill = Color.Empty;
            brand.Border = Color.Empty;
            brand.Radius = 0;
            brand.BackColor = Color.FromArgb(0x0B, 0x3E, 0xA0);
            brand.Bounds = new Rectangle(0, 0, bw, bh);
            brand.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            brand.PaintContent = PaintBrand;
            bodyHost.Controls.Add(brand);

            Panel p = new Panel();
            p.BackColor = Theme.Panel;
            p.Bounds = new Rectangle(bw, 0, Math.Max(300, bodyHost.Width - bw), bh);
            p.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            bodyHost.Controls.Add(p);

            int cw = Math.Min(470, Math.Max(300, p.Width - 64));
            int cx = Math.Max(24, (p.Width - cw) / 2);

            if (wBusy)
            {
                Label t = MkLabel(wMsg, Ui.F(16F, FontStyle.Bold), Theme.Text);
                t.Location = new Point(cx, 150);
                p.Controls.Add(t);
                Label d = MkLabel(wSub, Ui.F(9.5F), Theme.Muted);
                d.Location = new Point(cx, 196);
                p.Controls.Add(d);
                NoteBar nb = new NoteBar();
                nb.Tone = "info";
                nb.Text = "这个过程通常需要 2–6 秒，请保持网络连接，不要关闭窗口。";
                nb.Bounds = new Rectangle(cx, 238, cw, 36);
                p.Controls.Add(nb);
                return;
            }

            int y = 40;
            Label title = MkLabel("登录校园网", Ui.F(17F, FontStyle.Bold), Theme.Text);
            title.Location = new Point(cx, y);
            p.Controls.Add(title);
            y += 36;
            Label sub = MkLabel("首次使用：填写账号并选择接入方式，认证通过后即可开始守护。", Ui.F(9F), Theme.Muted);
            sub.Location = new Point(cx, y);
            p.Controls.Add(sub);
            y += 30;

            // 学号
            Label lUser = MkLabel("学号 / 账号", Ui.F(8.5F, FontStyle.Bold), Theme.Text2);
            lUser.Location = new Point(cx, y);
            p.Controls.Add(lUser);
            y += 20;
            UiInput inUser = new UiInput();
            inUser.Bounds = new Rectangle(cx, y, cw, 38);
            inUser.Value = wUser;
            inUser.Box.TextChanged += delegate { wUser = inUser.Value; UpdateWizardButton(); };
            p.Controls.Add(inUser);
            y += 46;

            // 密码
            Label lPass = MkLabel("密码", Ui.F(8.5F, FontStyle.Bold), Theme.Text2);
            lPass.Location = new Point(cx, y);
            p.Controls.Add(lPass);
            y += 20;
            UiInput inPass = new UiInput();
            inPass.Bounds = new Rectangle(cx, y, cw, 38);
            inPass.Value = wPass;
            inPass.UsePassword = !wShowPass;
            inPass.Box.TextChanged += delegate { wPass = inPass.Value; UpdateWizardButton(); };
            p.Controls.Add(inPass);
            FlatButton btnEye = new FlatButton();
            btnEye.Kind = BtnKind.Subtle;
            btnEye.Text = wShowPass ? "隐藏" : "显示";
            btnEye.Font = Ui.F(8.5F, FontStyle.Regular);
            btnEye.Bounds = new Rectangle(cx + cw - 56, y + 5, 48, 28);
            btnEye.Click += delegate { wShowPass = !wShowPass; Ui.Post(this, delegate { ShowLogin(); }); };
            p.Controls.Add(btnEye);
            btnEye.BringToFront();
            y += 46;

            // 接入方式（下拉）
            Label lMode = MkLabel("接入方式", Ui.F(8.5F, FontStyle.Bold), Theme.Text2);
            lMode.Location = new Point(cx, y);
            p.Controls.Add(lMode);
            y += 20;
            UiSelect selMode = new UiSelect();
            selMode.SetItems(ModeLabels, ModeIndexOf(wMode));
            selMode.Bounds = new Rectangle(cx, y, cw, 38);
            selMode.SelectedIndexChanged += delegate
            {
                wMode = ModeValues[Math.Max(0, Math.Min(ModeValues.Length - 1, selMode.SelectedIndex))];
                Ui.Post(this, delegate { ShowLogin(); });
            };
            p.Controls.Add(selMode);
            y += 44;

            Label modeNote = MkLabel(ModeNoteOf(wMode), Ui.F(8F), Theme.Muted);
            modeNote.Location = new Point(cx, y);
            p.Controls.Add(modeNote);
            y += 24;

            NoteBar hint = new NoteBar();
            hint.Tone = WizardHintTone();
            hint.Text = WizardHintText();
            hint.Bounds = new Rectangle(cx, y, cw, 36);
            p.Controls.Add(hint);
            y += 46;

            // 运营商：仅当有效链路为无线时显示
            if (WizardEffectiveLink() == "wifi")
            {
                Label lOp = MkLabel("运营商", Ui.F(8.5F, FontStyle.Bold), Theme.Text2);
                lOp.Location = new Point(cx, y);
                p.Controls.Add(lOp);
                y += 20;
                UiSelect selOp = new UiSelect();
                selOp.SetItems(OpLabels, OpIndexOf(wSuffix));
                selOp.Bounds = new Rectangle(cx, y, cw, 38);
                selOp.SelectedIndexChanged += delegate
                {
                    wSuffix = OpSuffix[Math.Max(0, Math.Min(OpSuffix.Length - 1, selOp.SelectedIndex))];
                };
                p.Controls.Add(selOp);
                y += 46;
            }
            else
            {
                Label lOpNote = MkLabel("运营商：校园网（有线认证无需运营商；若回退到 WiFi 会使用该运营商）", Ui.F(8F), Theme.Muted);
                lOpNote.Location = new Point(cx, y + 4);
                p.Controls.Add(lOpNote);
                y += 28;
            }

            CheckLine ckAuto = new CheckLine();
            ckAuto.Title = "开机自动启动";
            ckAuto.Checked = cfg.autoStart;
            ckAuto.Bounds = new Rectangle(cx - 3, y, 150, 30);
            ckAuto.CheckedChanged += delegate
            {
                cfg.autoStart = ckAuto.Checked;
                cfg.Save();
                if (cfg.autoStart) AutoStart.Register(cfg.keepAlive); else AutoStart.Unregister();
            };
            p.Controls.Add(ckAuto);

            CheckLine ckKeep = new CheckLine();
            ckKeep.Title = "登录后保持后台守护";
            ckKeep.Checked = wKeep;
            ckKeep.Bounds = new Rectangle(cx + 146, y, 210, 30);
            ckKeep.CheckedChanged += delegate
            {
                wKeep = ckKeep.Checked;
                UpdateWizardButton();
            };
            p.Controls.Add(ckKeep);
            y += 40;

            if (wErr.Length > 0)
            {
                NoteBar nbErr = new NoteBar();
                nbErr.Tone = "err";
                nbErr.Text = wErr;
                nbErr.Bounds = new Rectangle(cx, y, cw, wErr.Length > 24 ? 52 : 36);
                p.Controls.Add(nbErr);
                y += nbErr.Height + 10;
            }

            FlatButton btn = new FlatButton();
            btn.Kind = BtnKind.Primary;
            btn.Font = Ui.F(10F, FontStyle.Bold);
            btn.Bounds = new Rectangle(cx, y, cw, 44);
            btn.Click += delegate { StartWizardLogin(); };
            p.Controls.Add(btn);
            btnWizard = btn;
            UpdateWizardButton();
            y += 56;

            Label foot = MkLabel("账号密码仅保存在本机（%APPDATA%\\ZzuliAutoLogin），不会上传到任何第三方。", Ui.F(8F), Theme.Muted);
            foot.Location = new Point(cx, y);
            p.Controls.Add(foot);
        }

        private FlatButton btnWizard;

        private void UpdateWizardButton()
        {
            if (btnWizard == null || btnWizard.IsDisposed) return;
            bool ok = CanWizardSubmit();
            btnWizard.Enabled = ok && !wBusy;
            btnWizard.Text = wKeep ? "登录并开始守护" : "登录（不驻留后台）";
        }

        private bool CanWizardSubmit()
        {
            return wUser != null && wUser.Trim().Length > 0 && !string.IsNullOrEmpty(wPass);
        }

        private void PaintBrand(Graphics g, Rectangle r)
        {
            Rectangle rr = new Rectangle(0, 0, Math.Max(4, r.Width), Math.Max(4, r.Height));
            using (LinearGradientBrush b = new LinearGradientBrush(rr, Color.FromArgb(0x1A, 0x6C, 0xEF), Color.FromArgb(0x07, 0x36, 0x8F), 55f))
                g.FillRectangle(b, r);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(24, 255, 255, 255)))
            {
                g.FillEllipse(b, r.Width - 190, -90, 320, 320);
                g.FillEllipse(b, -120, r.Height - 180, 300, 300);
            }
            try
            {
                Bitmap bmp = AppIcons.MainBitmap;
                if (bmp != null)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush wb = new SolidBrush(Color.FromArgb(242, 255, 255, 255)))
                        g.FillEllipse(wb, 33, 27, 46, 46);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bmp, 38, 32, 36, 36);
                }
            }
            catch { }
            Ui.Txt(g, "ZZULI AutoLogin", Ui.F(10.5F, FontStyle.Bold), Color.White, new Rectangle(86, 30, 260, 22), Ui.FL);
            Ui.Txt(g, "郑州轻工业大学 · 校园网自动登录", Ui.F(8.5F), Color.FromArgb(210, 255, 255, 255), new Rectangle(86, 50, 320, 18), Ui.FL);

            int hy = Math.Max(126, r.Height / 2 - 130);
            Ui.Txt(g, "连网这件事，", Ui.F(21F, FontStyle.Bold), Color.White, new Rectangle(36, hy, r.Width - 50, 46), Ui.FL);
            Ui.Txt(g, "交给它就好。", Ui.F(21F, FontStyle.Bold), Color.White, new Rectangle(36, hy + 46, r.Width - 50, 46), Ui.FL);

            string[] lines = new string[] {
                "自动识别有线 / 无线链路并选择对应门户",
                "掉线、被挤下线、重启后自动恢复网络",
                "状态变化才提醒，不打扰你"
            };
            int ly = hy + 116;
            for (int i = 0; i < lines.Length; i++)
            {
                int y = ly + i * 32;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(46, 255, 255, 255))) g.FillEllipse(b, 38, y + 6, 18, 18);
                using (Pen p = new Pen(Color.White, 1.8f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawLines(p, new PointF[] { new PointF(42.5f, y + 15), new PointF(45.5f, y + 18), new PointF(51.5f, y + 11.5f) });
                }
                Ui.Txt(g, lines[i], Ui.F(9.5F), Color.FromArgb(235, 255, 255, 255), new Rectangle(66, y, r.Width - 86, 30), Ui.FL);
            }
            Ui.Txt(g, "单文件 exe · 免安装 · 开机自启可选", Ui.F(8.5F), Color.FromArgb(170, 255, 255, 255), new Rectangle(36, r.Height - 44, r.Width - 50, 20), Ui.FL);
        }

        private string WizardEffectiveLink()
        {
            if (wMode == "wired") return "wired";
            if (wMode == "wireless") return "wifi";
            try { return NetUtil.HasWiredUp() ? "wired" : "wifi"; } catch { return "wired"; }
        }

        private string WizardHintText()
        {
            bool wiredUp = false;
            try { wiredUp = NetUtil.HasWiredUp(); } catch { }
            if (wMode == "wired")
                return wiredUp ? "已检测到已连接的有线网络，将直接认证 10.30.1.19（无需选择运营商）。" : "未检测到已连接的网线：请插入网线，或改用「自动 / 无线 WiFi」。";
            if (wMode == "wireless")
                return "用 WiFi「" + cfg.ssid + "」认证 10.168.6.10；未连接时自动连接该 WiFi。";
            return wiredUp ? "自动：检测到网线，将优先走有线认证（10.30.1.19）。" : "自动：当前没有可用有线，将使用 WiFi「" + cfg.ssid + "」认证（10.168.6.10）。";
        }

        private string WizardHintTone()
        {
            if (wMode == "wired")
            {
                bool wiredUp = false;
                try { wiredUp = NetUtil.HasWiredUp(); } catch { }
                return wiredUp ? "ok" : "warn";
            }
            if (wMode == "wireless") return "info";
            bool w = false;
            try { w = NetUtil.HasWiredUp(); } catch { }
            return w ? "ok" : "info";
        }

        private string ModeNoteOf(string m)
        {
            if (m == "wired") return "只用网线认证：直接连 10.30.1.19，不依赖 WiFi。";
            if (m == "wireless") return "只用 WiFi 认证：连接 zzuli-student 后走 10.168.6.10 门户。";
            return "自动：有线优先；拔掉网线后自动切到 WiFi 并认证。";
        }

        private void StartWizardLogin()
        {
            if (wBusy) return;
            if (!CanWizardSubmit())
            {
                wErr = "请先填写学号和密码";
                Ui.Post(this, delegate { ShowLogin(); });
                return;
            }
            wErr = "";
            wBusy = true;
            wMsg = "正在检测网络链路…";
            wSub = "检查网线、WiFi 与网卡状态";
            ShowLogin();
            Thread t = new Thread(WizardLoginWorker);
            t.IsBackground = true;
            t.Start();
        }

        private void WizardPhase(string msg, string sub)
        {
            wMsg = msg;
            wSub = sub;
            Ui.Post(this, delegate { if (wBusy) ShowLogin(); });
        }

        private void WizardFail(string msg)
        {
            wBusy = false;
            wErr = msg;
            wMsg = "";
            wSub = "";
            Ui.Post(this, delegate { ShowLogin(); });
        }

        private void WizardLoginWorker()
        {
            try
            {
                Thread.Sleep(500);
                string mode = wMode;
                NetAdapter ad;
                if (mode == "wireless") ad = NetUtil.PickAdapter("wireless");
                else if (mode == "wired") ad = NetUtil.PickAdapter("wired");
                else ad = NetUtil.PickAdapter("auto");

                if (ad == null)
                {
                    if (mode == "wired") WizardFail("未检测到有线网卡，请检查网线或改用「自动 / 无线 WiFi」");
                    else if (mode == "wireless") WizardFail("未检测到无线网卡，请改用有线或「自动」");
                    else WizardFail("未检测到可用网卡，请检查网络连接后重试");
                    return;
                }
                if (string.IsNullOrEmpty(ad.IPv4))
                {
                    if (mode == "wired") WizardFail("网线未连接或尚未获取到 IP，请插好网线稍候重试");
                    else if (mode == "wireless") WizardFail("WiFi 未连接（" + cfg.ssid + "），请先手动连接后重试");
                    else WizardFail("未检测到可用网络（网线 / WiFi 均未就绪），请检查后重试");
                    return;
                }
                bool wireless = ad.IsWireless;
                bool wired = !wireless;
                if (mode == "wired" && wireless)
                {
                    WizardFail("未检测到已连接的网线，请插入网线或改用其他接入方式");
                    return;
                }

                if (wireless) WizardPhase("正在认证无线门户 10.168.6.10…", "账号将拼接运营商后缀：" + AppConfig.OperatorLabel(wSuffix));
                else WizardPhase("正在认证有线门户 10.30.1.19…", "有线认证直接使用学号，无需运营商");

                // 使用配置副本尝试登录，失败时不污染内存中的 cfg
                AppConfig trial = AppConfig.Load();
                trial.username = wUser.Trim();
                trial.password = wPass;
                trial.accountSuffix = wSuffix;
                trial.netMode = wMode;
                trial.keepAlive = wKeep;

                PortalSite site = PortalClient.SiteFor(trial, wired);
                string mac = NetUtil.GetMac(ad.Name);
                LoginResult r = PortalClient.Login(trial, site, ad.IPv4, mac, wired);
                if (r == null || !r.Ok)
                {
                    string m = r == null ? "" : (r.Msg ?? "");
                    if (m.IndexOf("本时段禁止上网") >= 0)
                    {
                        Ui.Post(this, delegate { FinishWizard(wireless, true); });
                        return;
                    }
                    WizardFail("认证失败：" + (m.Length > 0 ? m : "请检查学号、密码与接入方式"));
                    return;
                }

                WizardPhase("认证已提交，正在验证能否真正上网…", "稍等几秒，确认门户已放行外网访问");
                Thread.Sleep(3000);
                bool online = false;
                try { online = PortalClient.HasInternet(trial); } catch { }
                if (!online)
                {
                    Thread.Sleep(2500);
                    try { online = PortalClient.HasInternet(trial); } catch { }
                }
                if (!online)
                {
                    WizardFail(wireless ? "门户提示认证成功，但网络仍无法访问：请检查运营商是否选对" : "门户提示认证成功，但网络仍无法访问，请稍后重试");
                    return;
                }
                Ui.Post(this, delegate { FinishWizard(wireless, false); });
            }
            catch (Exception ex)
            {
                WizardFail("登录异常：" + ex.Message);
            }
        }

        private void FinishWizard(bool wireless, bool night)
        {
            wBusy = false;
            wErr = "";
            wMsg = "";
            wSub = "";
            cfg.username = wUser.Trim();
            cfg.password = wPass;
            cfg.accountSuffix = wSuffix;
            cfg.netMode = wMode;
            cfg.keepAlive = wKeep;
            cfg.Save();
            if (cfg.autoStart) AutoStart.Register(cfg.keepAlive); else AutoStart.Unregister();
            daemon.Reload(cfg);
            daemon.Start();
            daemon.RequestLogin();
            view = "main";
            nav = "overview";
            ShowCurrentView();
            UpdateTrayIcon();
            Logger.Log("wizard login ok; link=" + (wireless ? "wifi" : "wired") + " mode=" + cfg.netMode);
            if (night) ToastAlways("校园网当前时段禁止上网", "设置已保存，守护进程会在允许上网后自动认证");
            else ToastAlways("校园网已登录", wireless ? "WiFi 认证成功，网络已连接" : "有线认证成功，网络已连接");
        }

        // ============================================================
        // 主界面框架（侧栏 + 内容区）
        // ============================================================
        private void BuildMainView()
        {
            int bw = Math.Max(700, bodyHost.Width);
            int bh = Math.Max(300, bodyHost.Height);

            Panel side = new Panel();
            side.BackColor = Theme.Sidebar;
            side.Bounds = new Rectangle(0, 0, 212, bh);
            side.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            side.Paint += delegate(object s, PaintEventArgs e)
            {
                Bitmap logoBmp = AppIcons.MainBitmap;
                if (logoBmp != null)
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
                        e.Graphics.FillEllipse(sb, 16, 16, 32, 32);
                    e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    e.Graphics.DrawImage(logoBmp, 21, 21, 22, 22);
                }
                using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, side.Width - 1, 0, side.Width - 1, side.Height);
            };

            content = new SoftPanel();
            content.BackColor = Theme.Panel;
            content.AutoScroll = false;   // 滚动由各页面容器自己负责（页面缓存，可多个页面同时存在）
            content.Bounds = new Rectangle(212, 0, Math.Max(200, bw - 212), bh);
            content.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            bodyHost.Controls.Add(content);
            bodyHost.Controls.Add(side);

            // 侧栏顶部品牌
            Label bn = MkLabel("校园网自动登录", Ui.F(10F, FontStyle.Bold), Theme.Text);
            bn.Location = new Point(54, 19);
            side.Controls.Add(bn);
            Label bs = MkLabel("ZZULI AutoLogin", Ui.F(8F), Theme.Muted);
            bs.Location = new Point(54, 36);
            side.Controls.Add(bs);

            int ny = 78;
            for (int i = 0; i < NavKeys.Length; i++)
            {
                string key = NavKeys[i];
                NavItem item = new NavItem();
                item.Text = NavLabels[i];
                item.Active = (nav == key);
                if (key == "notify" && !cfg.notifyEnabled) item.Badge = "关";
                item.Bounds = new Rectangle(12, ny, 188, 38);
                item.Click += delegate { if (nav == key) return; nav = key; Ui.Post(this, delegate { SwitchPage(); }); };
                side.Controls.Add(item);
                navItems.Add(item);
                navItemKeys.Add(key);
                ny += 42;
            }

            // 侧栏底部状态卡
            AppStatus st = AppStatus.Load();
            miniSnap = st;
            DrawBox mini = new DrawBox();
            mini.Fill = Theme.Panel;
            mini.Border = Theme.Line;
            mini.Radius = 12;
            mini.Bounds = new Rectangle(12, Math.Max(ny + 10, bh - 58 - 62), 188, 58);
            mini.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            mini.PaintContent = delegate(Graphics g, Rectangle r) { PaintMiniStatus(g, r, miniSnap); };
            side.Controls.Add(mini);
            miniBox = mini;

            Label foot1 = MkLabel(cfg.keepAlive ? "后台守护：保持连接" : "后台守护：随软件退出", Ui.F(8F), cfg.keepAlive ? Theme.Muted : Theme.Warn);
            sideFoot1 = foot1;
            foot1.Location = new Point(18, bh - 44);
            foot1.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            side.Controls.Add(foot1);
            Label foot2 = MkLabel("v2.1 · 单文件免安装", Ui.F(8F), Theme.Muted);
            foot2.Location = new Point(18, bh - 26);
            foot2.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            side.Controls.Add(foot2);
        }

        private void PaintMiniStatus(Graphics g, Rectangle r, AppStatus st)
        {
            Color c;
            string txt;
            if (st.state == "online") { c = Theme.Ok; txt = "在线"; }
            else if (st.state == "busy") { c = Theme.Warn; txt = "连接中"; }
            else { c = Theme.Err; txt = "离线"; }
            using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, 14, 15, 8, 8);
            Ui.Txt(g, txt, Ui.F(9.5F, FontStyle.Bold), Theme.Text, new Rectangle(28, 8, r.Width - 34, 22), Ui.FL);
            Ui.Txt(g, "IP " + (string.IsNullOrEmpty(st.ip) ? "—" : st.ip), Ui.F(8F), Theme.Muted, new Rectangle(14, 32, r.Width - 24, 16), Ui.FL);
        }

        // 当前页面构建目标：优先写入 pageHost（页面缓存容器），否则退回 content
        private Control PageTarget()
        {
            return (pageHost != null) ? (Control)pageHost : content;
        }

        private int PageW()
        {
            Control t = PageTarget();
            int w = t.ClientSize.Width - 48 - 18;
            return Math.Max(560, w);
        }

        private void ClearPage()
        {
            // 注意：这里只清理当前页容器里的控件。
            // 不要在这里把 diagCard / btnDiag / pingRows / btnPing 清空 —— 页面有缓存，
            // 其它页构建时若把它们置空，会导致已缓存的诊断页 / 概览页「按钮没反应、进度不刷新」。
            // 这些字段由各自的页面构建方法负责重置（BuildDiagPage / BuildOverviewPage）。
            ClearControls(PageTarget());
            if (pageHost != null) { try { pageHost.AutoScrollPosition = new Point(0, 0); } catch { } }
        }

        private DrawBox MakeCard(int x, int y, int w, int h)
        {
            DrawBox b = new DrawBox();
            b.Fill = Theme.Panel;
            b.Border = Theme.Line;
            b.Radius = 14;
            b.Bounds = new Rectangle(x, y, w, h);
            PageTarget().Controls.Add(b);
            return b;
        }

        // 覆盖在卡片上的控件（透明底，置顶）
        private T Ov<T>(T c, int x, int y, int w, int h) where T : Control
        {
            c.Bounds = new Rectangle(x, y, w, h);
            PageTarget().Controls.Add(c);
            c.BringToFront();
            return c;
        }

        private Label Lbl(string text, float pt, FontStyle fs, Color c, int x, int y, int w, int h, ContentAlignment align, bool wrap)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = Ui.F(pt, fs);
            l.ForeColor = c;
            l.BackColor = Color.Transparent;
            l.AutoSize = false;
            l.UseMnemonic = false;
            l.AutoEllipsis = !wrap;
            l.Bounds = new Rectangle(x, y, w, h);
            l.TextAlign = align;
            PageTarget().Controls.Add(l);
            l.BringToFront();
            return l;
        }

        private FlatButton Btn(string text, BtnKind kind, float pt, EventHandler onClick)
        {
            FlatButton b = new FlatButton();
            b.Kind = kind;
            b.Text = text;
            b.Font = Ui.F(pt, FontStyle.Bold);
            b.Click += onClick;
            return b;
        }

        // ============================================================
        // 概览页
        // ============================================================
        private void BuildOverviewPage()
        {
            ClearPage();
            pingRows.Clear();
            btnPing = null;
            ovUpdated = null;
            int W = PageW();
            AppStatus st = AppStatus.Load();
            string link = StatusLink(st);
            bool online = st.state == "online";

            Lbl("概览", 15F, FontStyle.Bold, Theme.Text, 0, 2, W - 120, 28, ContentAlignment.MiddleLeft, false);
            ovUpdated = Lbl(UpdatedText(st), 8.5F, FontStyle.Regular, Theme.Muted, 0, 30, W - 120, 18, ContentAlignment.MiddleLeft, false);
            FlatButton bCheck = Btn("立即检测", BtnKind.Subtle, 9F, delegate { daemon.RequestLogin(); });
            Ov(bCheck, W - 96, 6, 96, 32);

            // Hero
            AppStatus stSnap = st;
            string linkSnap = link;
            DrawBox hero = MakeCard(0, 58, W, 150);
            hero.PaintContent = delegate(Graphics g, Rectangle r) { PaintHero(g, r, stSnap, linkSnap); };
            FlatButton bRe = Btn("立即重新认证", BtnKind.Primary, 9F, delegate
            {
                daemon.RequestLogin();
                ToastAlways("已触发重新认证", "守护进程会立即检测并尝试登录");
            });
            Ov(bRe, W - 148, 58 + 40, 124, 36);
            FlatButton bDiagJump = Btn("网络测试", BtnKind.Ghost, 9F, delegate { nav = "diag"; Ui.Post(this, delegate { ShowMain(); }); });
            Ov(bDiagJump, W - 148, 58 + 84, 124, 32);

            int colW = (W - 14) / 2;
            int y1 = 222;

            // 保持网络连接卡
            MakeCard(0, y1, colW, 158);
            Lbl("保持网络连接", 10F, FontStyle.Bold, Theme.Text, 18, y1 + 16, 220, 20, ContentAlignment.MiddleLeft, false);
            Lbl("始终保持网络连接", 9.5F, FontStyle.Bold, Theme.Text, 18, y1 + 44, colW - 90, 20, ContentAlignment.MiddleLeft, false);
            Lbl("开启后常驻托盘并自动重连；关闭后退出软件即停止全部服务。", 8.5F, FontStyle.Regular, Theme.Muted, 18, y1 + 64, colW - 100, 34, ContentAlignment.TopLeft, true);
            ToggleSwitch swKeep = new ToggleSwitch();
            swKeep.Checked = cfg.keepAlive;
            swKeep.CheckedChanged += delegate
            {
                cfg.keepAlive = swKeep.Checked;
                cfg.Save();
                if (cfg.autoStart) AutoStart.Register(cfg.keepAlive);
                ToastAlways("始终保持网络连接：" + (cfg.keepAlive ? "已开启" : "已关闭"), cfg.keepAlive ? "退出后仍会在后台守护网络" : "退出软件将停止所有守护服务");
                Ui.Post(this, delegate { ShowMain(); });
            };
            Ov(swKeep, colW - 18 - 44, y1 + 44, 44, 26);
            NoteBar nbKeep = new NoteBar();
            nbKeep.Tone = cfg.keepAlive ? "ok" : "warn";
            nbKeep.Text = cfg.keepAlive ? "当前：常驻后台，掉线自动重连。" : "当前：不驻留后台，退出即停服务。";
            Ov(nbKeep, 18, y1 + 104, colW - 36, 36);

            // 链路状态卡
            NetAdapter wAd = null, wlAd = null;
            try
            {
                foreach (NetAdapter a in NetUtil.ListAdapters())
                {
                    if (!a.IsWireless && wAd == null) wAd = a;
                    if (a.IsWireless && wlAd == null) wlAd = a;
                }
            }
            catch { }
            bool wiredUp = wAd != null && wAd.Up && !string.IsNullOrEmpty(wAd.IPv4);
            bool wifiUp = wlAd != null && wlAd.Up && !string.IsNullOrEmpty(wlAd.IPv4);
            string wifiName = wifiUp ? NetUtil.GetWifiSsid() : "";
            if (string.IsNullOrEmpty(wifiName)) wifiName = cfg.ssid;
            string wiredSub = wiredUp ? ("以太网 · IP " + wAd.IPv4) : "网线未连接或正在获取 IP";
            string wifiSub = wifiUp ? (wifiName + " · IP " + wlAd.IPv4) : "WiFi 未连接（自动模式会尝试连接）";
            DrawBox cLink = MakeCard(colW + 14, y1, colW, 158);
            cLink.PaintContent = delegate(Graphics g, Rectangle r)
            {
                Ui.Txt(g, "链路状态", Ui.F(10F, FontStyle.Bold), Theme.Text, new Rectangle(18, 14, 200, 22), Ui.FL);
                DrawLinkRow(g, r, 44, true, wiredUp, (online && link == "wired") ? "当前使用" : (online ? "备用" : "未使用"), wiredSub);
                DrawLinkRow(g, r, 94, false, wifiUp, (online && link == "wifi") ? "当前使用" : (online ? "备用" : "未使用"), wifiSub);
                Ui.Txt(g, "自动模式优先有线；拔掉网线后自动切到 WiFi。", Ui.F(8F), Theme.Muted, new Rectangle(18, 140, r.Width - 36, 16), Ui.FL);
            };

            // 延迟测试卡
            int y2 = y1 + 158 + 14;
            MakeCard(0, y2, colW, 146);
            Lbl("延迟测试", 10F, FontStyle.Bold, Theme.Text, 18, y2 + 16, 200, 20, ContentAlignment.MiddleLeft, false);
            btnPing = Btn(pingBusy ? "测试中…" : "重新测试", BtnKind.Subtle, 8.5F, delegate { RunPingTest(); });
            btnPing.Enabled = !pingBusy;
            Ov(btnPing, colW - 18 - 76, y2 + 12, 76, 28);
            string[] pl = new string[] { "本机网关", "认证门户", "外网（百度）" };
            int[] pv = new int[] { pingGw, pingPortal, pingWeb };
            for (int i = 0; i < 3; i++)
            {
                BarRow br = new BarRow();
                br.Label = pl[i];
                br.ValueText = pv[i] < 0 ? "--" : pv[i] + " ms";
                br.Ratio = pv[i] < 0 ? 0 : Math.Min(1.0, pv[i] / 150.0);
                Ov(br, 18, y2 + 44 + i * 28, colW - 36, 22);
                pingRows.Add(br);
            }
            Lbl("更多指标（DNS / 丢包 / 测速）见「网络诊断」", 8F, FontStyle.Regular, Theme.Muted, 18, y2 + 128, colW - 36, 16, ContentAlignment.MiddleLeft, false);

            // 账号卡
            DrawBox cAcc = MakeCard(colW + 14, y2, colW, 146);
            cAcc.PaintContent = delegate(Graphics g, Rectangle r) { PaintAccountCard(g, r); };
            FlatButton bEdit = Btn("编辑账号与网络", BtnKind.Ghost, 8.5F, delegate { nav = "account"; Ui.Post(this, delegate { ShowMain(); }); });
            Ov(bEdit, colW + 14 + 18, y2 + 104, 128, 30);
        }

        private void PaintHero(Graphics g, Rectangle r, AppStatus st, string link)
        {
            bool online = st.state == "online";
            bool busy = st.state == "busy";
            bool night = st.state == "offline" && st.detail != null && st.detail.IndexOf("禁止上网") >= 0;
            bool elsewhere = st.state == "offline" && st.detail != null && st.detail.IndexOf("仍在线于") >= 0;
            Color tone;
            string badge;
            if (online) { tone = Theme.Ok; badge = "在线"; }
            else if (busy) { tone = Theme.Warn; badge = "连接中"; }
            else { tone = Theme.Err; badge = "离线"; }

            Font fBadge = Ui.F(8.5F, FontStyle.Bold);
            int bw = Ui.Measure(g, badge, fBadge).Width + 34;
            Ui.FillRound(g, new RectangleF(20, 18, bw, 24), 12, online ? Theme.OkSoft : (busy ? Theme.WarnSoft : Theme.ErrSoft));
            using (SolidBrush b = new SolidBrush(tone)) g.FillEllipse(b, 29, 27, 7, 7);
            Ui.Txt(g, badge, fBadge, tone, new Rectangle(40, 18, bw - 16, 24), Ui.FL);

            string h;
            if (online) h = (link == "wired" ? "有线已联网" : "WiFi 已联网");
            else if (busy) h = "正在连接…";
            else if (night) h = "夜间禁网时段";
            else if (elsewhere) h = "账号在其他终端在线";
            else h = "当前未联网";
            Ui.Txt(g, h, Ui.F(17F, FontStyle.Bold), Theme.Text, new Rectangle(20, 50, r.Width - 170, 34), Ui.FL);

            string detail = st.detail == null ? "" : st.detail;
            Ui.Txt(g, detail, Ui.F(9.5F), Theme.Text2, new Rectangle(20, 90, r.Width - 176, 22), Ui.FL);

            string[] chips = new string[] {
                "链路：" + (link == "wired" ? "有线网线" : "WiFi " + cfg.ssid),
                "IP：" + (string.IsNullOrEmpty(st.ip) ? "—" : st.ip),
                "模式：" + ModeLabelOf(cfg.netMode)
            };
            Font fChip = Ui.F(8.5F);
            int cx = 20;
            for (int i = 0; i < chips.Length; i++)
            {
                int w = Ui.Measure(g, chips[i], fChip).Width + 20;
                if (cx + w > r.Width - 160) break;
                Ui.FillRound(g, new RectangleF(cx, 116, w, 24), 12, Theme.Panel3);
                Ui.Txt(g, chips[i], fChip, Theme.Text2, new Rectangle(cx, 116, w, 24), Ui.FC);
                cx += w + 8;
            }
        }

        private void DrawLinkRow(Graphics g, Rectangle r, int y, bool wired, bool up, string tag, string sub)
        {
            bool active = tag == "当前使用";
            if (active) Ui.FillRound(g, new RectangleF(10, y, r.Width - 20, 44), 10, Theme.AccentSoft);
            string name = wired ? "有线" : "WiFi";
            Ui.FillRound(g, new RectangleF(20, y + 11, 46, 22), 8, active ? Theme.Panel : Theme.Panel3);
            Ui.Txt(g, name, Ui.F(8.5F, FontStyle.Bold), active ? Theme.Accent : Theme.Text2, new Rectangle(20, y + 11, 46, 22), Ui.FC);
            Ui.Txt(g, sub, Ui.F(9F), up ? Theme.Text : Theme.Muted, new Rectangle(74, y + 4, r.Width - 74 - 70, 18), Ui.FL);
            Ui.Txt(g, tag, Ui.F(7.5F), Theme.Muted, new Rectangle(74, y + 22, r.Width - 74 - 70, 16), Ui.FL);
            if (up) Ui.Txt(g, "可用", Ui.F(8.5F, FontStyle.Bold), Theme.Ok, new Rectangle(r.Width - 64, y, 52, 44), Ui.FR);
            else Ui.Txt(g, "未连接", Ui.F(8.5F), Theme.Muted, new Rectangle(r.Width - 70, y, 58, 44), Ui.FR);
        }

        private void PaintAccountCard(Graphics g, Rectangle r)
        {
            Ui.Txt(g, "账号", Ui.F(10F, FontStyle.Bold), Theme.Text, new Rectangle(18, 14, 200, 22), Ui.FL);
            string[][] rows = new string[][] {
                new string[] { "学号", MaskUser() },
                new string[] { "接入方式", ModeLabelOf(cfg.netMode) },
                new string[] { "运营商（无线）", AppConfig.OperatorLabel(cfg.accountSuffix) }
            };
            for (int i = 0; i < rows.Length; i++)
            {
                int y = 42 + i * 19;
                Ui.Txt(g, rows[i][0], Ui.F(9F), Theme.Text2, new Rectangle(18, y, 140, 18), Ui.FL);
                Ui.Txt(g, rows[i][1], Ui.F(9F, FontStyle.Bold), Theme.Text, new Rectangle(r.Width - 200, y, 182, 18), Ui.FR);
            }
        }

        private void RunPingTest()
        {
            if (pingBusy) return;
            pingBusy = true;
            if (btnPing != null && !btnPing.IsDisposed) { btnPing.Text = "测试中…"; btnPing.Enabled = false; }
            bool wired = StatusLink(AppStatus.Load()) == "wired";
            string alias = NetUtil.GetActiveAlias(wired);
            PortalSite site = PortalClient.SiteFor(cfg, wired);
            string portalHost = "";
            try { portalHost = new Uri(site.Portal).Host; } catch { }
            Thread t = new Thread(delegate()
            {
                try
                {
                    string gw = string.IsNullOrEmpty(alias) ? "" : NetUtil.GetGateway(alias);
                    int g = string.IsNullOrEmpty(gw) ? -1 : NetDiag.PingMs(gw, 1200);
                    int p = string.IsNullOrEmpty(portalHost) ? -1 : NetDiag.PingMs(portalHost, 1200);
                    int w = NetDiag.PingMs("www.baidu.com", 1500);
                    if (w < 0) w = NetDiag.PingMs("223.5.5.5", 1500);
                    pingGw = g;
                    pingPortal = p;
                    pingWeb = w;
                }
                catch { }
                pingBusy = false;
                Ui.Post(this, delegate { UpdatePingUI(); });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void UpdatePingUI()
        {
            if (btnPing != null && !btnPing.IsDisposed && btnPing.Parent != null)
            {
                btnPing.Text = "重新测试";
                btnPing.Enabled = true;
            }
            int[] vals = new int[] { pingGw, pingPortal, pingWeb };
            for (int i = 0; i < pingRows.Count && i < 3; i++)
            {
                BarRow br = pingRows[i];
                if (br == null || br.IsDisposed) continue;
                br.ValueText = vals[i] < 0 ? "--" : vals[i] + " ms";
                br.Ratio = vals[i] < 0 ? 0 : Math.Min(1.0, vals[i] / 150.0);
                br.Invalidate();
            }
        }

        // ============================================================
        // 账号与网络页
        // ============================================================
        private void BuildAccountPage()
        {
            ClearPage();
            int W = PageW();
            Lbl("账号与网络", 15F, FontStyle.Bold, Theme.Text, 0, 2, 400, 28, ContentAlignment.MiddleLeft, false);
            Lbl("修改学号密码、运营商、网卡模式与启动行为。保存后会立即按新设置重新检测。", 8.5F, FontStyle.Regular, Theme.Muted, 0, 30, W, 18, ContentAlignment.MiddleLeft, false);

            int colW = (W - 14) / 2;
            int y0 = 58;
            int h0 = 384;
            MakeCard(0, y0, colW, h0);
            MakeCard(colW + 14, y0, colW, h0);

            // ---- 左：账号 ----
            Lbl("账号", 10F, FontStyle.Bold, Theme.Text, 18, y0 + 16, 120, 20, ContentAlignment.MiddleLeft, false);
            Lbl("学号 / 账号", 8.5F, FontStyle.Bold, Theme.Text2, 18, y0 + 48, 200, 18, ContentAlignment.MiddleLeft, false);
            UiInput uiUser = new UiInput();
            uiUser.Value = cfg.username;
            Ov(uiUser, 18, y0 + 68, colW - 36, 38);
            Lbl("密码", 8.5F, FontStyle.Bold, Theme.Text2, 18, y0 + 116, 200, 18, ContentAlignment.MiddleLeft, false);
            UiInput uiPass = new UiInput();
            uiPass.Value = cfg.password;
            uiPass.UsePassword = true;
            Ov(uiPass, 18, y0 + 136, colW - 36, 38);
            Lbl("运营商（仅无线认证需要）", 8.5F, FontStyle.Bold, Theme.Text2, 18, y0 + 184, 260, 18, ContentAlignment.MiddleLeft, false);
            UiSelect uiOp = new UiSelect();
            uiOp.SetItems(OpLabels, OpIndexOf(cfg.accountSuffix));
            Ov(uiOp, 18, y0 + 204, colW - 36, 38);
            Lbl("有线认证不需要运营商；使用「自动 / 无线 WiFi」时按此处选择拼接账号后缀。", 8F, FontStyle.Regular, Theme.Muted, 18, y0 + 250, colW - 36, 34, ContentAlignment.TopLeft, true);
            FlatButton bSave = Btn("保存设置", BtnKind.Primary, 9F, delegate
            {
                cfg.username = uiUser.Value.Trim();
                cfg.password = uiPass.Value;
                cfg.accountSuffix = OpSuffix[Math.Max(0, Math.Min(OpSuffix.Length - 1, uiOp.SelectedIndex))];
                cfg.Save();
                daemon.Reload(cfg);
                daemon.RequestLogin();
                ToastAlways("设置已保存", "已按新设置重新检测网络");
            });
            Ov(bSave, 18, y0 + 314, 104, 38);
            Lbl("保存后会自动重新检测并尝试认证。", 8F, FontStyle.Regular, Theme.Muted, 134, y0 + 324, colW - 156, 18, ContentAlignment.MiddleLeft, false);

            // ---- 右：网络与启动 ----
            int xr = colW + 14;
            Lbl("网络与启动", 10F, FontStyle.Bold, Theme.Text, xr + 18, y0 + 16, 200, 20, ContentAlignment.MiddleLeft, false);
            Lbl("网卡模式", 8.5F, FontStyle.Bold, Theme.Text2, xr + 18, y0 + 48, 200, 18, ContentAlignment.MiddleLeft, false);
            SegControl seg = new SegControl();
            seg.SetItems(new string[] { "自动（优先有线）", "有线", "无线 WiFi" }, ModeIndexOf(cfg.netMode));
            seg.Height = 34;
            Ov(seg, xr + 18, y0 + 68, seg.Width, 34);
            seg.SelectedChanged += delegate
            {
                cfg.netMode = ModeValues[Math.Max(0, Math.Min(ModeValues.Length - 1, seg.SelectedIndex))];
                cfg.Save();
                daemon.Reload(cfg);
                daemon.RequestLogin();
                ToastAlways("网卡模式已切换为：" + ModeLabelOf(cfg.netMode), "守护进程将立即按新模式检测网络");
            };
            Lbl("自动：优先有线；拔掉网线后自动切换到 WiFi 并认证。", 8F, FontStyle.Regular, Theme.Muted, xr + 18, y0 + 110, colW - 36, 18, ContentAlignment.MiddleLeft, false);

            Lbl("开机自动启动", 9.5F, FontStyle.Bold, Theme.Text, xr + 18, y0 + 152, 220, 20, ContentAlignment.MiddleLeft, false);
            Lbl("登录 Windows 后自动运行（保持连接时含看门狗）。", 8F, FontStyle.Regular, Theme.Muted, xr + 18, y0 + 172, colW - 90, 18, ContentAlignment.MiddleLeft, false);
            ToggleSwitch tgAuto = new ToggleSwitch();
            tgAuto.Checked = cfg.autoStart;
            tgAuto.CheckedChanged += delegate
            {
                cfg.autoStart = tgAuto.Checked;
                cfg.Save();
                if (cfg.autoStart) AutoStart.Register(cfg.keepAlive); else AutoStart.Unregister();
                ToastAlways("开机自动启动已" + (cfg.autoStart ? "开启" : "关闭"), cfg.autoStart ? "下次登录 Windows 将自动运行" : "已移除开机启动项与看门狗任务");
            };
            Ov(tgAuto, xr + colW - 18 - 44, y0 + 156, 44, 26);

            Panel div = new Panel();
            div.BackColor = Theme.Line;
            Ov(div, xr + 18, y0 + 208, colW - 36, 1);

            Lbl("始终保持网络连接", 9.5F, FontStyle.Bold, Theme.Text, xr + 18, y0 + 224, 240, 20, ContentAlignment.MiddleLeft, false);
            Lbl("开启：常驻托盘并自动重连；关闭：退出软件即停止全部守护服务。", 8F, FontStyle.Regular, Theme.Muted, xr + 18, y0 + 244, colW - 100, 32, ContentAlignment.TopLeft, true);
            ToggleSwitch tgKeep = new ToggleSwitch();
            tgKeep.Checked = cfg.keepAlive;
            tgKeep.CheckedChanged += delegate
            {
                cfg.keepAlive = tgKeep.Checked;
                cfg.Save();
                if (cfg.autoStart) AutoStart.Register(cfg.keepAlive);
                ToastAlways("始终保持网络连接：" + (cfg.keepAlive ? "已开启" : "已关闭"), cfg.keepAlive ? "退出后仍会在后台守护网络" : "退出软件将停止所有守护服务");
                Ui.Post(this, delegate { ShowMain(); });
            };
            Ov(tgKeep, xr + colW - 18 - 44, y0 + 228, 44, 26);

            NoteBar nb = new NoteBar();
            nb.Tone = cfg.keepAlive ? "ok" : "warn";
            nb.Text = cfg.keepAlive ? "当前：始终保持连接（推荐）" : "当前：不再保持连接，退出即停止全部服务";
            Ov(nb, xr + 18, y0 + 300, colW - 36, 38);
        }

        // ============================================================
        // 通知页
        // ============================================================
        private void BuildNotifyPage()
        {
            ClearPage();
            int W = PageW();
            Lbl("通知", 15F, FontStyle.Bold, Theme.Text, 0, 2, 300, 28, ContentAlignment.MiddleLeft, false);
            Lbl("只在状态变化时弹出 Windows 右下角通知，不重复轰炸。", 8.5F, FontStyle.Regular, Theme.Muted, 0, 30, W, 18, ContentAlignment.MiddleLeft, false);

            int colW = (W - 14) / 2;
            int y0 = 58;
            int hL = 388, hR = 300;
            MakeCard(0, y0, colW, hL);
            MakeCard(colW + 14, y0, colW, hR);

            // ---- 左：总开关 + 分项 ----
            Lbl("状态变化通知", 10F, FontStyle.Bold, Theme.Text, 18, y0 + 16, 240, 20, ContentAlignment.MiddleLeft, false);
            Lbl("掉线、恢复、被挤下线、夜间禁网等状态变化时提醒。", 8.5F, FontStyle.Regular, Theme.Muted, 18, y0 + 36, colW - 100, 32, ContentAlignment.TopLeft, true);
            ToggleSwitch tg = new ToggleSwitch();
            tg.Checked = cfg.notifyEnabled;
            tg.CheckedChanged += delegate
            {
                cfg.notifyEnabled = tg.Checked;
                cfg.Save();
                Ui.Post(this, delegate { ShowMain(); });
            };
            Ov(tg, colW - 18 - 44, y0 + 20, 44, 26);

            Panel div = new Panel();
            div.BackColor = Theme.Line;
            Ov(div, 18, y0 + 78, colW - 36, 1);

            Lbl("提醒哪些事件", 8.5F, FontStyle.Bold, Theme.Text2, 18, y0 + 88, 200, 18, ContentAlignment.MiddleLeft, false);

            string[] kinds = new string[] { "online", "offline", "login-fail", "night-ban", "wifi-connected" };
            string[] titles = new string[] { "登录成功 / 网络恢复", "掉线 / 被挤下线", "多次认证失败", "夜间禁网时段", "WiFi 断开后自动重连" };
            string[] descs = new string[] {
                "认证成功、从掉线恢复联网时提醒",
                "检测到未认证或网络不可用时提醒",
                "连续重试仍失败时提醒一次",
                "门户提示「本时段禁止上网」时提醒",
                "自动连回 zzuli-student 并拿到 IP 时提醒"
            };
            bool[] vals = new bool[] { cfg.notifyOnline, cfg.notifyOffline, cfg.notifyFail, cfg.notifyNight, cfg.notifyWifi };
            for (int i = 0; i < kinds.Length; i++)
            {
                CheckLine ck = new CheckLine();
                ck.Title = titles[i];
                ck.Desc = descs[i];
                ck.Checked = vals[i];
                ck.Enabled = cfg.notifyEnabled;
                string kind = kinds[i];
                ck.CheckedChanged += delegate { SetNotifyKind(kind, ck.Checked); };
                Ov(ck, 12, y0 + 110 + i * 44, colW - 24, 42);
            }
            CheckLine ckS = new CheckLine();
            ckS.Title = "提示音";
            ckS.Desc = "发送通知时播放系统提示音";
            ckS.Checked = cfg.notifySound;
            ckS.Enabled = cfg.notifyEnabled;
            ckS.CheckedChanged += delegate { cfg.notifySound = ckS.Checked; cfg.Save(); };
            Ov(ckS, 12, y0 + 110 + 5 * 44, colW - 24, 42);

            // ---- 右：预览 + 间隔 ----
            int xr = colW + 14;
            Lbl("通知预览", 10F, FontStyle.Bold, Theme.Text, xr + 18, y0 + 16, 200, 20, ContentAlignment.MiddleLeft, false);
            DrawBox pv = new DrawBox();
            pv.Fill = Theme.Panel2;
            pv.Border = Theme.Line;
            pv.Radius = 12;
            pv.PaintContent = delegate(Graphics g, Rectangle r) { PaintToastPreview(g, r); };
            Ov(pv, xr + 18, y0 + 46, colW - 36, 76);

            Lbl("同类通知最小间隔（秒）", 8.5F, FontStyle.Bold, Theme.Text2, xr + 18, y0 + 140, 240, 18, ContentAlignment.MiddleLeft, false);
            UiInput uiCd = new UiInput();
            uiCd.DigitsOnly = true;
            uiCd.Value = cfg.notifyCooldownSec.ToString();
            uiCd.Box.TextChanged += delegate
            {
                int v;
                if (int.TryParse(uiCd.Value, out v))
                {
                    if (v < 0) v = 0;
                    if (v > 86400) v = 86400;
                    cfg.notifyCooldownSec = v;
                    cfg.Save();
                }
            };
            Ov(uiCd, xr + colW - 18 - 90, y0 + 132, 90, 34);
            Lbl("状态变化通知本身只会弹一次；此项用于同一条提醒在短时间内反复出现时的合并。", 8F, FontStyle.Regular, Theme.Muted, xr + 18, y0 + 172, colW - 36, 32, ContentAlignment.TopLeft, true);

            Label lPvHint = null;
            FlatButton bPv = Btn("发送预览通知", BtnKind.Ghost, 9F, delegate
            {
                ToastAlways("校园网已登录", "门户认证成功，网络已连接 · 这是一条预览通知");
                try
                {
                    if (lPvHint != null && !lPvHint.IsDisposed)
                    {
                        lPvHint.Text = "已发送预览通知：请查看屏幕右下角（若没弹出，请检查系统「勿扰 / 专注」模式或通知总开关）。";
                        lPvHint.ForeColor = Theme.Ok;
                    }
                }
                catch { }
            });
            Ov(bPv, xr + 18, y0 + 210, 132, 34);
            lPvHint = Lbl("实际通知为 Windows 右下角系统横幅，样式随系统主题变化。", 8F, FontStyle.Regular, Theme.Muted, xr + 18, y0 + 256, colW - 36, 34, ContentAlignment.TopLeft, true);
        }

        private void SetNotifyKind(string kind, bool v)
        {
            if (kind == "online") cfg.notifyOnline = v;
            else if (kind == "offline") cfg.notifyOffline = v;
            else if (kind == "login-fail") cfg.notifyFail = v;
            else if (kind == "night-ban") cfg.notifyNight = v;
            else if (kind == "wifi-connected") cfg.notifyWifi = v;
            cfg.Save();
        }

        private void PaintToastPreview(Graphics g, Rectangle r)
        {
            Ui.Round(g, 14, 18, 36, 36, 10, Theme.Accent, Color.Empty, 0);
            using (Pen p = new Pen(Color.White, 2.4f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLines(p, new PointF[] { new PointF(23f, 36f), new PointF(29f, 42f), new PointF(41f, 28f) });
            }
            Ui.Txt(g, "校园网自动登录", Ui.F(8F), Theme.Muted, new Rectangle(62, 12, r.Width - 130, 16), Ui.FL);
            Ui.Txt(g, "校园网已登录", Ui.F(9.5F, FontStyle.Bold), Theme.Text, new Rectangle(62, 28, r.Width - 110, 20), Ui.FL);
            Ui.Txt(g, "门户认证成功，网络已连接", Ui.F(8.5F), Theme.Text2, new Rectangle(62, 48, r.Width - 80, 16), Ui.FL);
            Ui.Txt(g, "刚刚", Ui.F(8F), Theme.Muted, new Rectangle(r.Width - 56, 12, 42, 16), Ui.FR);
        }

        // ============================================================
        // 网络诊断页
        // ============================================================
        private void BuildDiagPage()
        {
            ClearPage();
            diagCard = null;
            btnDiag = null;
            int W = PageW();
            Lbl("网络诊断", 15F, FontStyle.Bold, Theme.Text, 0, 2, 300, 28, ContentAlignment.MiddleLeft, false);
            Lbl("逐项实测：网关 / 门户 / 会话 / DNS / 外网连通 / 丢包抖动 / 上下行测速。", 8.5F, FontStyle.Regular, Theme.Muted, 0, 30, W - 110, 18, ContentAlignment.MiddleLeft, false);
            btnDiag = Btn(diagRunning ? "测试中…" : "开始测试", BtnKind.Primary, 9F, delegate { RunDiagnostics(); });
            btnDiag.Enabled = !diagRunning;
            Ov(btnDiag, W - 100, 6, 100, 34);

            diagCard = MakeCard(0, 58, W, 592);
            diagCard.PaintContent = delegate(Graphics g, Rectangle r) { PaintDiagCard(g, r); };
        }

        private void PaintDiagCard(Graphics g, Rectangle r)
        {
            AppStatus st = AppStatus.Load();
            string link = StatusLink(st);
            int Wc = r.Width;
            int colWid = (Wc - 44) / 4;
            DrawSummaryCell(g, 22, 14, colWid, "当前链路", link == "wired" ? "有线" : "WiFi");
            DrawSummaryCell(g, 22 + colWid, 14, colWid, "本机 IP", string.IsNullOrEmpty(st.ip) ? "—" : st.ip);
            DrawSummaryCell(g, 22 + colWid * 2, 14, colWid, "认证门户", link == "wired" ? "10.30.1.19" : "10.168.6.10");
            string verdict = "未测试";
            if (diagRows.Count > 0) verdict = diagRunning ? ("测试中 " + diagPct + "%") : lastDiagSummary;
            DrawSummaryCell(g, 22 + colWid * 3, 14, colWid, "测试结论", verdict);

            using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 18, 70, Wc - 18, 70);

            if (diagRows.Count == 0)
            {
                Ui.Txt(g, "点击右上角「开始测试」，将对当前网络做一次完整体检（约 10–20 秒）。", Ui.F(9F), Theme.Muted, new Rectangle(22, 96, Wc - 44, 30), Ui.FL);
                return;
            }
            int y = 84;
            for (int i = 0; i < diagRows.Count; i++)
            {
                DiagRow d = diagRows[i];
                Color dot;
                Color stateCol;
                string stateTxt;
                if (d.State == 0) { dot = Theme.LineStrong; stateCol = Theme.Muted; stateTxt = "等待"; }
                else if (d.State == 1)
                {
                    // 测试中：蓝色圆点 + 旋转圆弧 + 动态省略号（让用户一眼看到在跑）
                    dot = Theme.Accent; stateCol = Theme.Accent; stateTxt = null;
                }
                else
                {
                    bool bad = d.Result.IndexOf("不可") >= 0 || d.Result.IndexOf("超时") >= 0 || d.Result.IndexOf("失败") >= 0 || d.Result.IndexOf("未认证") >= 0;
                    // Info：仅作参考的中性结果（如无线门户不回报会话但外网实测正常），灰色显示、不判异常
                    if (d.Info) { dot = Theme.Muted; stateCol = Theme.Muted; }
                    else { dot = bad ? Theme.Warn : Theme.Ok; stateCol = bad ? Theme.Warn : Theme.Ok; }
                    stateTxt = d.Result;
                }
                using (SolidBrush b = new SolidBrush(dot)) g.FillEllipse(b, 24, y + 14, 8, 8);
                Ui.Txt(g, d.Name, Ui.F(9.5F, FontStyle.Bold), Theme.Text, new Rectangle(42, y + 4, 220, 22), Ui.FL);
                Ui.Txt(g, d.Desc, Ui.F(8F), Theme.Muted, new Rectangle(42, y + 24, Wc - 42 - 270, 18), Ui.FL);
                if (stateTxt != null)
                {
                    Ui.Txt(g, stateTxt, Ui.F(9F, FontStyle.Bold), stateCol, new Rectangle(Wc - 22 - 250, y + 4, 250, 42), Ui.FR);
                }
                else
                {
                    Font fs = Ui.F(9F, FontStyle.Bold);
                    int dotsN = (diagAnimTick / 4) % 4;
                    string t = "测试中" + new string('.', dotsN);
                    Size ts = Ui.Measure(g, "测试中...", fs);
                    int tx = Wc - 22 - ts.Width - 24;
                    Ui.Txt(g, t, fs, stateCol, new Rectangle(tx, y + 4, ts.Width + 6, 42), Ui.FL);
                    System.Drawing.Drawing2D.SmoothingMode oldSm = g.SmoothingMode;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    float ang = (diagAnimTick * 36f) % 360f;
                    using (Pen sp = new Pen(Theme.Accent, 2f))
                    {
                        sp.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                        sp.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        g.DrawArc(sp, Wc - 22 - 14, y + 14, 14, 14, ang, 110);
                    }
                    g.SmoothingMode = oldSm;
                }
                using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 22, y + 48, Wc - 22, y + 48);
                y += 52;
            }
            int py = y + 22;
            float fullW = Wc - 44;
            int barH = 8;
            Ui.FillRound(g, new RectangleF(22, py, fullW, barH), barH / 2f, Theme.Panel3);
            if (diagRunning)
            {
                // 已完成的进度：淡色填充
                if (diagPct > 0)
                {
                    float fw = fullW * Math.Max(0, Math.Min(100, diagPct)) / 100f;
                    if (fw > 4) Ui.FillRound(g, new RectangleF(22, py, fw, barH), barH / 2f, Color.FromArgb(80, Theme.Accent));
                }
                // 流光：一段高亮在轨道上循环滑动（2.5 秒一圈），表示正在跑
                float seg = Math.Max(70f, fullW * 0.18f);
                int period = 28;
                float t = (diagAnimTick % period) / (float)period;
                float sx = 22 + (fullW - seg) * t;
                Ui.FillRound(g, new RectangleF(sx, py, seg, barH), barH / 2f, Theme.Accent);
            }
            else if (diagPct > 0)
            {
                float fw = fullW * Math.Max(0, Math.Min(100, diagPct)) / 100f;
                if (fw > 4) Ui.FillRound(g, new RectangleF(22, py, fw, barH), barH / 2f, Theme.Accent);
            }
            string statusLine;
            if (diagRunning)
            {
                int dotsN = (diagAnimTick / 4) % 4;
                statusLine = "正在测试 " + diagPct + "%" + new string('.', dotsN) + " 共 8 项，预计 10–20 秒";
            }
            else statusLine = "测试结果：" + lastDiagSummary;
            Ui.Txt(g, statusLine, Ui.F(8F), diagRunning ? Theme.Accent : Theme.Muted, new Rectangle(22, py + 12, Wc - 44, 16), Ui.FL);
        }

        private void DrawSummaryCell(Graphics g, int x, int y, int w, string label, string value)
        {
            Ui.Txt(g, label, Ui.F(8F), Theme.Muted, new Rectangle(x, y, w - 8, 16), Ui.FL);
            Ui.Txt(g, value, Ui.F(10F, FontStyle.Bold), Theme.Text, new Rectangle(x, y + 18, w - 8, 22), Ui.FL);
        }

        private void StartDiagAnim()
        {
            if (diagAnimTimer == null)
            {
                diagAnimTimer = new System.Windows.Forms.Timer();
                diagAnimTimer.Interval = 90;
                diagAnimTimer.Tick += delegate
                {
                    diagAnimTick++;
                    if (diagRunning && diagCard != null && !diagCard.IsDisposed && diagCard.Visible)
                    {
                        try { diagCard.Invalidate(); } catch { }
                    }
                };
            }
            diagAnimTick = 0;
            try { diagAnimTimer.Start(); } catch { }
        }

        private void RunDiagnostics()
        {
            if (diagRunning) return;
            diagRunning = true;
            diagPct = 0;
            lastDiagSummary = "测试中";
            bool wired = StatusLink(AppStatus.Load()) == "wired";
            string alias = NetUtil.GetActiveAlias(wired);
            diagRows = NetDiag.CreateRows(wired);
            if (btnDiag != null && !btnDiag.IsDisposed) { btnDiag.Text = "测试中…"; btnDiag.Enabled = false; }
            StartDiagAnim();                       // 立即启动旋转/流光动画，点击就有反应
            if (diagCard != null && !diagCard.IsDisposed) diagCard.Invalidate();

            List<DiagRow> rowsRef = diagRows;
            Thread t = new Thread(delegate()
            {
                NetDiag.Run(cfg, wired, alias, rowsRef,
                    delegate
                    {
                        Ui.Post(this, delegate
                        {
                            if (diagCard != null && !diagCard.IsDisposed) diagCard.Invalidate();
                        });
                    },
                    delegate(int pct)
                    {
                        diagPct = pct;
                        Ui.Post(this, delegate
                        {
                            if (diagCard != null && !diagCard.IsDisposed) diagCard.Invalidate();
                        });
                    },
                    delegate(string res)
                    {
                        diagRunning = false;
                        try { if (diagAnimTimer != null) diagAnimTimer.Stop(); } catch { }
                        if (res != null && res.StartsWith("err:")) lastDiagSummary = "异常：" + res.Substring(4);
                        else
                        {
                            bool extOk = rowsRef.Count > 4 && rowsRef[4].Result.StartsWith("可达");
                            lastDiagSummary = extOk ? "外网可达 · 网络正常" : "外网不可达 · 请检查认证";
                        }
                        Ui.Post(this, delegate
                        {
                            if (btnDiag != null && !btnDiag.IsDisposed) { btnDiag.Text = "开始测试"; btnDiag.Enabled = true; }
                            if (diagCard != null && !diagCard.IsDisposed) diagCard.Invalidate();
                        });
                    });
            });
            t.IsBackground = true;
            t.Start();
        }

        // ============================================================
        // 高级设置页
        // ============================================================
        private void BuildAdvancedPage()
        {
            ClearPage();
            int W = PageW();
            Lbl("高级设置", 15F, FontStyle.Bold, Theme.Text, 0, 2, 300, 28, ContentAlignment.MiddleLeft, false);
            Lbl("外观主题、巡检间隔、重试参数、日志与配置目录，以及退出并停止服务。", 8.5F, FontStyle.Regular, Theme.Muted, 0, 30, W, 18, ContentAlignment.MiddleLeft, false);

            // ---- 外观（主题切换，从顶栏移到这里） ----
            int ya = 58;
            MakeCard(0, ya, W, 92);
            Lbl("外观主题", 10F, FontStyle.Bold, Theme.Text, 18, ya + 16, 200, 20, ContentAlignment.MiddleLeft, false);
            Lbl("切换浅色 / 深色 / 跟随系统，立即生效并记住。", 8F, FontStyle.Regular, Theme.Muted, 18, ya + 40, 330, 18, ContentAlignment.MiddleLeft, false);
            SegControl segTheme = new SegControl();
            segTheme.SetItems(new string[] { "浅色", "深色", "跟随系统" }, cfg.theme == "light" ? 0 : (cfg.theme == "dark" ? 1 : 2));
            segTheme.SelectedChanged += delegate
            {
                cfg.theme = segTheme.SelectedIndex == 0 ? "light" : (segTheme.SelectedIndex == 1 ? "dark" : "system");
                cfg.Save();
                Theme.Set(ResolveThemeFromCfg(cfg));
                ApplyTitleBarTheme();
                Ui.Post(this, delegate { RebuildAll(); });
            };
            Ov(segTheme, W - 18 - segTheme.Width, ya + 31, segTheme.Width, 30);

            int y0 = ya + 92 + 14;
            MakeCard(0, y0, W, 322);
            Lbl("巡检与重试参数", 10F, FontStyle.Bold, Theme.Text, 18, y0 + 16, 300, 20, ContentAlignment.MiddleLeft, false);

            string[] names = new string[] { "在线巡检间隔（秒）", "WiFi 重连间隔（秒）", "每轮认证重试次数" };
            string[] descs = new string[] { "正常在线时每隔多久检测一次网络（10–3600）", "未连接 WiFi 时尝试连接 / 重试的间隔（5–600）", "单轮认证失败后的重试次数（1–10）" };
            int[] vals = new int[] { cfg.checkIntervalSec, cfg.wifiRetryIntervalSec, cfg.loginRetry };
            for (int i = 0; i < 3; i++)
            {
                int y = y0 + 50 + i * 54;
                Lbl(names[i], 9.5F, FontStyle.Bold, Theme.Text, 18, y, 280, 20, ContentAlignment.MiddleLeft, false);
                Lbl(descs[i], 8F, FontStyle.Regular, Theme.Muted, 18, y + 20, 380, 16, ContentAlignment.MiddleLeft, false);
                UiInput ui = new UiInput();
                ui.DigitsOnly = true;
                ui.Value = vals[i].ToString();
                int idx = i;
                ui.Box.TextChanged += delegate
                {
                    int v;
                    if (!int.TryParse(ui.Value, out v)) return;
                    if (idx == 0) { if (v < 10) v = 10; if (v > 3600) v = 3600; cfg.checkIntervalSec = v; }
                    else if (idx == 1) { if (v < 5) v = 5; if (v > 600) v = 600; cfg.wifiRetryIntervalSec = v; }
                    else { if (v < 1) v = 1; if (v > 10) v = 10; cfg.loginRetry = v; }
                    cfg.Save();
                };
                Ov(ui, W - 18 - 100, y + 2, 100, 36);
            }

            Panel div = new Panel();
            div.BackColor = Theme.Line;
            Ov(div, 18, y0 + 222, W - 36, 1);

            FlatButton bLog = Btn("查看运行日志", BtnKind.Ghost, 9F, delegate { OpenLog(); });
            Ov(bLog, 18, y0 + 238, 116, 34);
            FlatButton bDir = Btn("打开配置目录", BtnKind.Ghost, 9F, delegate
            {
                try
                {
                    Directory.CreateDirectory(Paths.AppDir);
                    Process.Start("explorer.exe", Paths.AppDir);
                }
                catch { }
            });
            Ov(bDir, 144, y0 + 238, 116, 34);
            FlatButton bQuit = Btn("退出并停止所有服务", BtnKind.DangerGhost, 9F, delegate { Quit(); });
            Ov(bQuit, 270, y0 + 238, 156, 34);

            Lbl("配置文件与日志位于 %APPDATA%\\ZzuliAutoLogin，不包含任何第三方信息。", 8F, FontStyle.Regular, Theme.Muted, 18, y0 + 284, W - 36, 18, ContentAlignment.MiddleLeft, false);
        }

        // ============================================================
        // 工具方法
        // ============================================================
        private string StatusLink(AppStatus st)
        {
            if (st != null && (st.link == "wired" || st.link == "wifi")) return st.link;
            if (cfg.netMode == "wired") return "wired";
            if (cfg.netMode == "wireless") return "wifi";
            return "wired";
        }

        private string UpdatedText(AppStatus st)
        {
            string t = st == null ? "" : (st.updatedAt ?? "");
            string today = DateTime.Now.ToString("yyyy/MM/dd");
            string sub = t.StartsWith(today) ? ("今天 " + t.Substring(today.Length).Trim()) : t;
            return "最近检测：" + (sub.Length > 0 ? sub : "—") + " · 在线巡检每 " + cfg.checkIntervalSec + " 秒";
        }

        private string MaskUser()
        {
            string u = cfg.username ?? "";
            if (u.Length <= 6) return u;
            return u.Substring(0, 4) + "****" + u.Substring(u.Length - 2);
        }

        private string ModeLabelOf(string m)
        {
            if (m == "wired") return "有线";
            if (m == "wireless") return "无线 WiFi";
            return "自动（优先有线）";
        }

        private int ModeIndexOf(string m)
        {
            for (int i = 0; i < ModeValues.Length; i++) if (ModeValues[i] == m) return i;
            return 0;
        }

        private int OpIndexOf(string suffix)
        {
            for (int i = 0; i < OpSuffix.Length; i++) if (OpSuffix[i] == suffix) return i;
            return 0;
        }

        // ============================================================
        // 托盘 / 退出 / 关闭
        // ============================================================
        private void InitTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("打开主界面", null, delegate { ShowFromTray(); });
            menu.Items.Add("立即重新认证", null, delegate { daemon.RequestLogin(); });
            menu.Items.Add("查看运行日志", null, delegate { OpenLog(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出并停止所有服务", null, delegate { Quit(); });
            tray = new NotifyIcon();
            tray.Icon = AppIcons.Main;
            tray.Text = "校园网自动登录";
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowFromTray(); };
            tray.Visible = true;
            UpdateTrayIcon();
            // 通知统一走托盘气泡（Win10/11 会以右下角系统横幅显示）
            Notifier.SetTray(tray, this);
            tray.BalloonTipClicked += delegate { ShowFromTray(); };
        }

        private void ShowFromTray()
        {
            try
            {
                this.Show();
                if (this.WindowState == FormWindowState.Minimized) this.WindowState = FormWindowState.Normal;
                this.Activate();
                this.BringToFront();
            }
            catch { }
        }

        private void UpdateTrayIcon()
        {
            try
            {
                if (tray == null) return;
                AppStatus st = AppStatus.Load();
                tray.Icon = AppIcons.ForState(st.state);
                string txt = "校园网自动登录 · " + (st.state == "online" ? "在线" : (st.state == "busy" ? "连接中" : "离线"));
                if (txt.Length > 60) txt = txt.Substring(0, 60);
                tray.Text = txt;
            }
            catch { }
        }

        private void OpenLog()
        {
            try
            {
                if (!File.Exists(Paths.LogPath)) File.WriteAllText(Paths.LogPath, "");
                Process.Start("notepad.exe", "\"" + Paths.LogPath + "\"");
            }
            catch { }
        }

        private void ToastAlways(string title, string body)
        {
            try { Notifier.Notify(title, body, "ui-" + DateTime.Now.Ticks, 0, true); } catch { }
        }

        // 状态签名：不含 updatedAt（「最近检测」时间每轮巡检都会变，若算进签名会导致每 60 秒重建一次概览页）。
        // updatedAt 的变化由 SyncStatusFromDisk 就地更新那一行小字。
        private static string StatusSig(AppStatus st)
        {
            if (st == null) return "";
            return (st.state ?? "") + "|" + (st.detail ?? "") + "|" + (st.ip ?? "") + "|" + (st.link ?? "");
        }

        private void OnDaemonStatusChanged()
        {
            Ui.Post(this, SyncStatusFromDisk);
        }

        // 从 status.json 同步界面状态；状态内容没变就什么都不做（避免无谓重建页面）。
        private void SyncStatusFromDisk()
        {
            try
            {
                AppStatus st = AppStatus.Load();
                string sig = StatusSig(st);
                if (sig == lastStatusSig)
                {
                    // 状态没变，仅「最近检测」时间可能变了 → 只改那一行小字，不重建页面
                    if (view == "main" && nav == "overview" && ovUpdated != null && !ovUpdated.IsDisposed && ovUpdated.Parent != null)
                    {
                        string txt = UpdatedText(st);
                        if (ovUpdated.Text != txt) ovUpdated.Text = txt;
                    }
                    return;
                }
                lastStatusSig = sig;
                UpdateTrayIcon();
                if (view != "main" || content == null || content.IsDisposed) return;
                miniSnap = st;
                if (miniBox != null && !miniBox.IsDisposed) miniBox.Invalidate();
                if (nav == "overview" && !diagRunning)
                {
                    // 正在看概览：立即按新状态重建概览页
                    SwitchPage(true);
                }
                else
                {
                    // 正在看别的页：把缓存的概览页作废，切回概览时会按最新状态重建
                    // （否则插上网线 / 切换链路后，回到概览仍显示旧的「WiFi 已联网」）
                    DropCachedPage("overview");
                }
            }
            catch { }
        }

        // 丢弃某一个页面的缓存（不动当前正在显示的那一页以外的任何东西）
        private void DropCachedPage(string key)
        {
            SoftPanel p;
            if (!pageCache.TryGetValue(key, out p)) return;
            pageCache.Remove(key);
            bool isCurrent = (nav == key);
            if (isCurrent) return; // 当前页由重建流程负责，不在这里销毁
            if (p != null)
            {
                try { if (content != null && !content.IsDisposed) content.Controls.Remove(p); } catch { }
                try { p.Dispose(); } catch { }
            }
        }

        private void Quit()
        {
            Logger.Log("ui: quit requested, stopping services");
            try { if (uiSyncTimer != null) uiSyncTimer.Stop(); } catch { }
            try { if (diagAnimTimer != null) diagAnimTimer.Stop(); } catch { }
            try { AutoStart.RemoveWatchdogTask(); } catch { }
            try { daemon.Stop(); } catch { }
            try { Notifier.ClearTray(tray); if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } } catch { }
            try { Application.Exit(); } catch { }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            if (cfg.HasAccount() && cfg.keepAlive)
            {
                // 保持连接：关闭窗口仅隐藏到托盘
                e.Cancel = true;
                this.Hide();
                return;
            }
            // 不保持连接（或尚未登录）：关闭窗口 = 退出并停止全部服务
            Logger.Log("ui: window closed, stop services (keepAlive=" + cfg.keepAlive + ")");
            try { AutoStart.RemoveWatchdogTask(); } catch { }
            try { daemon.Stop(); } catch { }
            try { if (tray != null) tray.Visible = false; } catch { }
        }
    }
}
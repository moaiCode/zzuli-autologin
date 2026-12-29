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
    public class MainForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        private AppConfig cfg;
        private DaemonEngine daemon;
        private NotifyIcon tray;
        private Panel bodyHost;
        private SoftPanel content;
        private SoftPanel pageHost;
        private Dictionary<string, SoftPanel> pageCache = new Dictionary<string, SoftPanel>();
        private List<NavItem> navItems = new List<NavItem>();
        private List<string> navItemKeys = new List<string>();
        private DrawBox sideStatusBox;
        private string sideStatusText = "";
        private string sideStatusTone = "muted";
        private string view = "login";
        private string nav = "overview";

        private static readonly string[] ModeLabels = new string[] { "自动（优先有线）", "有线（网线）", "无线 WiFi" };
        private static readonly string[] ModeValues = new string[] { "auto", "wired", "wireless" };
        private static readonly string[] OpLabels = new string[] { "校园网", "中国移动", "中国联通", "中国电信", "校园单宽" };
        private static readonly string[] OpSuffix = new string[] { "@zzulis", "@cmcc", "@unicom", "@telecom", "@other" };
        private static readonly string[] NavKeys = new string[] { "overview", "account", "notify", "diag", "advanced" };
        private static readonly string[] NavLabels = new string[] { "概览", "账号与网络", "通知", "网络诊断", "高级设置" };
        private static readonly string[] NavIcons = new string[] { "overview", "account", "notify", "diag", "advanced" };

        // ---------------- 登录引导页状态 ----------------
        private string wUser = "", wPass = "", wMode = "auto", wSuffix = "@zzulis";
        private bool wShowPass = false, wKeep = true, wAuto = true, wBusy = false;
        private string wMsg = "", wSub = "", wErr = "";
        private FlatButton btnWizard;
        private StatusLine loginStatus;
        private SoftPanel loginScroll;

        // ---------------- 概览页延迟测试 ----------------
        private int pingGw = -1, pingPortal = -1, pingWeb = -1;
        private bool pingBusy = false, hasPingResult = false;
        private DateTime lastPingAtUtc = DateTime.MinValue;
        private string pingEnvKey = "";
        private const int PingRefreshWindowSec = 60;
        private DrawBox pingCard;
        private FlatButton btnPing;
        private Label ovUpdated;

        // ---------------- 诊断页状态 ----------------
        private List<DiagRow> diagRows = new List<DiagRow>();
        private List<DiagRow> diagPlaceholder = new List<DiagRow>();
        private string diagState = "idle"; // idle | running | done | cancelled | error
        private bool diagRunning = false;
        private volatile bool diagCancelRequested = false;
        private volatile int diagRunId = 0;
        private int diagPct = 0;
        private string lastDiagSummary = "";
        private int lastDiagLevel = 1;
        private string lastDiagError = "";
        private DateTime lastDiagAtUtc = DateTime.MinValue;
        private string diagEnvKey = "", diagEnvDesc = "";
        private DrawBox diagCanvas;
        private FlatButton btnDiag;
        private bool lastAutoDiagOnline = false;
        private bool hasAutoDiagOnline = false;
        private const int AutoDiagMaxAgeSec = 180;

        // 当前网络环境快照
        private string curEnvLink = "wired", curEnvIp = "", curEnvPortal = "", curEnvAlias = "", curEnvGw = "", curEnvSsid = "";
        private string curEnvKey = "", curEnvDesc = "";

        // ---------------- 账号与网络草稿 ----------------
        private bool accLoaded = false, accShowPass = false, accPassEditing = false;
        private string accUser = "", accPass = "", accMode = "auto", accSuffix = "@zzulis";
        private string accError = "";
        private UiInput accUserInput, accPassInput;
        private UiSelect accOpSelect;
        private Label accOpLabel, accOpNote, accStatusLabel, accModeNote;
        private SegControl accModeSeg;
        private FlatButton accSaveBtn, accDiscardBtn, accPassEye;

        // ---------------- 通知草稿 ----------------
        private string notifyCooldownText = null;
        private string notifyCooldownError = "";
        private UiInput notifyCooldownInput;
        private Label notifyCooldownErrLabel, notifyTestHint;

        // ---------------- 高级设置草稿 ----------------
        private const int AdvCount = 7;
        private string[] advDraft = new string[AdvCount];
        private UiInput[] advInputs = new UiInput[AdvCount];
        private bool advTouched = false;
        private string advError = "";
        private Label advErrLabel;
        private FlatButton advSaveBtn;
        private SoftPanel advFooter;
        private bool diagDetailsExpanded = false;

        // ---------------- 定时器 ----------------
        private System.Windows.Forms.Timer uiSyncTimer;
        private System.Windows.Forms.Timer trimTimer;
        private System.Windows.Forms.Timer animTimer;
        private System.Windows.Forms.Timer installerSignalTimer;
        private int animTick = 0;
        private string lastStatusSig = "";
        private bool closingForQuit = false;

        public MainForm(AppConfig config, DaemonEngine engine)
        {
            cfg = config;
            daemon = engine;
            Theme.Set(ResolveThemeFromCfg(cfg));

            Text = "校园网自动登录 · v" + AppInfo.Version;
            Icon = AppIcons.Main;
            Font = Ui.F(Ui.PBody);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;

            Rectangle wa;
            try { wa = Screen.PrimaryScreen.WorkingArea; } catch { wa = new Rectangle(0, 0, 1366, 768); }
            int ww = Math.Min(1040, Math.Max(900, wa.Width - 40));
            int wh = Math.Min(720, Math.Max(620, wa.Height - 50));
            ClientSize = new Size(ww, wh);
            MinimumSize = new Size(900, 620);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            wUser = cfg.username;
            wPass = cfg.password;
            wMode = cfg.netMode;
            if (wMode != "wired" && wMode != "wireless") wMode = "auto";
            wSuffix = cfg.accountSuffix;
            wKeep = cfg.keepAlive;
            wAuto = cfg.autoStart;

            InitTray();

            bodyHost = new Panel();
            bodyHost.BackColor = Theme.Bg;
            Controls.Add(bodyHost);
            LayoutRoot();

            view = cfg.HasAccount() ? "main" : "login";
            nav = "overview";

            ShowCurrentView();

            this.Resize += delegate { LayoutRoot(); };
            this.ResizeEnd += delegate
            {
                if (view == "login") ShowLogin();
                else
                {
                    // Cached controls use absolute logical coordinates. Rebuild inactive pages
                    // lazily after a resize so their layout cannot retain the old width.
                    foreach (string key in NavKeys) if (key != nav) DropCachedPage(key);
                    RebuildCurrentPage(true);
                }
            };
            this.FormClosing += MainForm_FormClosing;
            this.FormClosed += MainForm_FormClosed;
            this.HandleCreated += delegate { ApplyTitleBarTheme(); };
            this.Shown += delegate
            {
                ApplyTitleBarTheme();
                SyncStatusFromDisk();
                if (view == "main" && cfg.HasAccount() && !daemon.IsRunning)
                    daemon.RequestCheck();
                AutoRefreshPingIfNeeded();
                ShowUpdateOutcomeIfAny();
                if (cfg.autoCheckUpdates || cfg.autoInstallUpdates) CheckUpdate(false);
                ThreadPool.QueueUserWorkItem(delegate { try { Thread.Sleep(4000); MemoryTrim.Trim(); } catch { } });
            };
            daemon.StatusChanged += OnDaemonStatusChanged;
            this.VisibleChanged += delegate
            {
                if (uiSyncTimer == null) return;
                if (this.Visible)
                {
                    SyncStatusFromDisk();
                    uiSyncTimer.Start();
                }
                else
                {
                    uiSyncTimer.Stop();
                    MemoryTrim.Trim();
                }
            };
            try
            {
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            }
            catch { }

            uiSyncTimer = new System.Windows.Forms.Timer();
            uiSyncTimer.Interval = 2000;
            uiSyncTimer.Tick += delegate { SyncStatusFromDisk(); };
            uiSyncTimer.Start();

            // This timer stays active even while the window is hidden in the tray, so an
            // installer or updater can ask the running instance to exit gracefully.
            installerSignalTimer = new System.Windows.Forms.Timer();
            installerSignalTimer.Interval = 1000;
            installerSignalTimer.Tick += delegate
            {
                if (closingForQuit) return;
                try
                {
                    if (UpdateLock.IsActive(Paths.UpdateLockPath))
                    {
                        Logger.Log("update/install: active lock detected, exiting gracefully");
                        ExitForUpdate();
                    }
                    else
                    {
                        UpdateLock.CleanupStale(Paths.UpdateLockPath);
                        int upid = Thread.VolatileRead(ref launchedUpdaterPid);
                        if (upid > 0)
                        {
                            bool alive = false;
                            try { using (Process up = Process.GetProcessById(upid)) alive = !up.HasExited; }
                            catch (ArgumentException) { alive = false; }
                            if (!alive)
                            {
                                Interlocked.Exchange(ref launchedUpdaterPid, 0);
                                string msg = "更新程序未完成安装，已取消更新。";
                                try
                                {
                                    if (File.Exists(Paths.UpdateResultPath))
                                    {
                                        string text = File.ReadAllText(Paths.UpdateResultPath).Trim();
                                        if (text.Length > 0) msg = text;
                                        File.Delete(Paths.UpdateResultPath);
                                    }
                                }
                                catch { }
                                Logger.Log("update: updater exited before coordination; update cancelled");
                                SetUpdateStatus(msg, "err");
                                ResetUpdateBusy();
                                ToastAlways("更新失败", msg);
                            }
                        }
                    }
                }
                catch { }
            };
            installerSignalTimer.Start();

            trimTimer = new System.Windows.Forms.Timer();
            trimTimer.Interval = 180000;
            trimTimer.Tick += delegate
            {
                try
                {
                    if (!this.Visible || this.WindowState == FormWindowState.Minimized) MemoryTrim.Trim();
                }
                catch { }
            };
            trimTimer.Start();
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

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            try
            {
                if (cfg.theme != "system") return;
                bool dark = ResolveThemeFromCfg(cfg);
                if (dark == Theme.Dark) return;
                Ui.Post(this, delegate
                {
                    if (cfg.theme != "system") return;
                    bool now = ResolveThemeFromCfg(cfg);
                    if (now == Theme.Dark) return;
                    Theme.Set(now);
                    ApplyTitleBarTheme();
                    RebuildAllForTheme();
                });
            }
            catch { }
        }

        private void RebuildAllForTheme()
        {
            if (bodyHost == null || bodyHost.IsDisposed) return;
            this.BackColor = Theme.Bg;
            this.ForeColor = Theme.Text;
            bodyHost.SuspendLayout();
            ClearControls(bodyHost);
            content = null;
            pageHost = null;
            pageCache.Clear();
            navItems.Clear();
            navItemKeys.Clear();
            sideStatusBox = null;
            pingCard = null;
            btnPing = null;
            diagCanvas = null;
            btnDiag = null;
            loginScroll = null;
            loginStatus = null;
            btnWizard = null;
            accUserInput = null; accPassInput = null; accOpSelect = null; accModeSeg = null;
            accOpLabel = null; accOpNote = null; accStatusLabel = null; accSaveBtn = null; accDiscardBtn = null; accPassEye = null;
            notifyCooldownInput = null; notifyCooldownErrLabel = null; notifyTestHint = null;
            for (int i = 0; i < AdvCount; i++) advInputs[i] = null;
            advErrLabel = null; advSaveBtn = null;
            if (view == "login") BuildLoginView();
            else
            {
                BuildMainView();
                SwitchPage(true, true);
            }
            bodyHost.ResumeLayout(true);
            MemoryTrim.Trim();
        }

        private static void ClearControls(Control parent)
        {
            int n = parent.Controls.Count;
            if (n == 0) return;
            Control[] arr = new Control[n];
            parent.Controls.CopyTo(arr, 0);
            parent.Controls.Clear();
            for (int i = 0; i < arr.Length; i++) { try { arr[i].Dispose(); } catch { } }
        }

        private void LayoutRoot()
        {
            if (bodyHost == null) return;
            bodyHost.Bounds = new Rectangle(0, 0, Math.Max(200, ClientSize.Width), Math.Max(100, ClientSize.Height));
        }

        // ============================================================
        // 视图切换
        // ============================================================
        private void ShowCurrentView()
        {
            if (view == "login") ShowLogin(); else ShowMainView();
        }

        private void ResetPageRefs()
        {
            content = null;
            pageHost = null;
            pageCache.Clear();
            navItems.Clear();
            navItemKeys.Clear();
            sideStatusBox = null;
            pingCard = null;
            btnPing = null;
            diagCanvas = null;
            btnDiag = null;
            loginScroll = null;
            loginStatus = null;
            btnWizard = null;
        }

        private void ShowLogin()
        {
            bodyHost.SuspendLayout();
            ClearControls(bodyHost);
            ResetPageRefs();
            BuildLoginView();
            bodyHost.ResumeLayout(true);
        }

        private void ShowMainView()
        {
            bodyHost.SuspendLayout();
            ClearControls(bodyHost);
            ResetPageRefs();
            BuildMainView();
            SwitchPage(true, false);
            bodyHost.ResumeLayout(true);
        }

        private void RebuildCurrentPage(bool skipAuto)
        {
            if (view != "main" || content == null || content.IsDisposed) return;
            SwitchPage(true, skipAuto);
        }

        // ============================================================
        // 主框架（侧栏 + 内容区）
        // ============================================================
        private void BuildMainView()
        {
            int bw = Math.Max(700, bodyHost.Width);
            int bh = Math.Max(300, bodyHost.Height);

            SoftPanel side = new SoftPanel();
            side.BackColor = Theme.Sidebar;
            side.Bounds = new Rectangle(0, 0, 200, bh);
            side.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            side.Paint += delegate(object s, PaintEventArgs e) { PaintSidebar(e.Graphics, side); };
            bodyHost.Controls.Add(side);

            content = new SoftPanel();
            content.BackColor = Theme.Bg;
            content.AutoScroll = false;
            content.Bounds = new Rectangle(200, 0, Math.Max(200, bw - 200), bh);
            content.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            bodyHost.Controls.Add(content);

            int ny = 80;
            for (int i = 0; i < NavKeys.Length; i++)
            {
                string key = NavKeys[i];
                NavItem item = new NavItem();
                item.Text = NavLabels[i];
                item.AccessibleName = NavLabels[i];
                item.AccessibleRole = AccessibleRole.PageTab;
                item.IconKey = NavIcons[i];
                item.Active = (nav == key);
                if (key == "notify" && !cfg.notifyEnabled) item.Badge = "关";
                item.BackColor = Theme.Sidebar;
                item.Bounds = new Rectangle(12, ny, 176, 42);
                item.Click += delegate { RequestNav(key); };
                int idx = i;
                item.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Up) { e.Handled = true; FocusNav((idx + NavKeys.Length - 1) % NavKeys.Length); }
                    else if (e.KeyCode == Keys.Down) { e.Handled = true; FocusNav((idx + 1) % NavKeys.Length); }
                };
                side.Controls.Add(item);
                navItems.Add(item);
                navItemKeys.Add(key);
                ny += 46;
            }

            sideStatusBox = new DrawBox();
            sideStatusBox.Fill = Color.Empty;
            sideStatusBox.Border = Color.Empty;
            sideStatusBox.Radius = 0;
            sideStatusBox.BackColor = Theme.Sidebar;
            sideStatusBox.Bounds = new Rectangle(12, bh - 60, 176, 44);
            sideStatusBox.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            sideStatusBox.PaintContent = delegate(Graphics g, Rectangle r) { PaintSideStatus(g, r); };
            side.Controls.Add(sideStatusBox);

            AppStatus st = StatusStore.Peek();
            UpdateSideStatus(st);
        }

        private void FocusNav(int index)
        {
            if (index >= 0 && index < navItems.Count && navItems[index] != null && !navItems[index].IsDisposed)
                navItems[index].Focus();
        }

        private void PaintSidebar(Graphics g, Control side)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Bitmap logo = AppIcons.MainBitmap;
            if (logo != null)
            {
                using (SolidBrush sb = new SolidBrush(Theme.Dark ? Color.White : Theme.Card))
                    g.FillEllipse(sb, 20, 20, 34, 34);
                using (Pen p = new Pen(Theme.Border, 1f))
                    g.DrawEllipse(p, 20.5f, 20.5f, 33, 33);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(logo, 26, 26, 22, 22);
            }
            Ui.Txt(g, "校园网自动登录", Ui.F(Ui.PBody, FontStyle.Bold), Theme.Text, new Rectangle(64, 22, 128, 30), Ui.FL);
            using (Pen p = new Pen(Theme.Border, 1f))
                g.DrawLine(p, side.Width - 1, 0, side.Width - 1, side.Height);
        }

        private void PaintSideStatus(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = Theme.TextOf(sideStatusTone);
            using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, 10, r.Height / 2f - 4, 8, 8);
            Ui.Txt(g, sideStatusText, Ui.F(Ui.PSmall, FontStyle.Bold), Theme.Text2, new Rectangle(26, 0, r.Width - 28, r.Height), Ui.FL);
        }

        private void UpdateSideStatus(AppStatus st)
        {
            string text = "未登录";
            string tone = "muted";
            if (cfg != null && cfg.HasAccount())
            {
                if (st == null || st.state == "unknown") { text = "待检测"; tone = "muted"; }
                else if (st.state == "uncertain") { text = "外网待验证"; tone = "warn"; }
                else if (st.state == "online") { text = cfg.keepAlive ? "在线" : "上次：在线"; tone = "ok"; }
                else if (st.state == "busy") { text = "连接中"; tone = "warn"; }
                else if (st.state == "offline")
                {
                    string d = st.detail ?? "";
                    if (d.IndexOf("禁止上网") >= 0) { text = "夜间禁网"; tone = "warn"; }
                    else { text = "离线"; tone = "err"; }
                }
                else if (st.state == "stopped") { text = "已暂停"; tone = "muted"; }
                else { text = "离线"; tone = "err"; }
            }
            if (text == sideStatusText && tone == sideStatusTone && sideStatusBox != null) return;
            sideStatusText = text;
            sideStatusTone = tone;
            if (sideStatusBox != null && !sideStatusBox.IsDisposed) sideStatusBox.Invalidate();
        }

        // ============================================================
        // 导航与页面缓存
        // ============================================================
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
        }

        private void RequestNav(string key)
        {
            if (nav == key) return;
            if (nav == "account" && AccDirty())
            {
                DialogResult dr = AppDialog.ShowDialog(this, "有未保存的更改", "账号与网络页有尚未保存的更改，是否先保存再切换页面？", "保存并切换", BtnKind.Primary, "放弃更改", "取消");
                if (dr == DialogResult.Cancel) { SyncSidebarState(); return; }
                if (dr == DialogResult.Yes)
                {
                    if (!SaveAccountChanges()) { SyncSidebarState(); return; }
                    DropCachedPage("account");
                }
                else
                {
                    ResetAccDraft();
                    DropCachedPage("account");
                }
            }
            else if (nav == "advanced" && AdvDirty())
            {
                DialogResult dr = AppDialog.ShowDialog(this, "有未保存的更改", "高级设置有尚未保存的参数更改，是否先保存再切换页面？", "保存并切换", BtnKind.Primary, "放弃更改", "取消");
                if (dr == DialogResult.Cancel) { SyncSidebarState(); return; }
                if (dr == DialogResult.Yes)
                {
                    if (!SaveAdvancedDraft()) { SyncSidebarState(); return; }
                    DropCachedPage("advanced");
                }
                else
                {
                    ResetAdvDraft();
                    DropCachedPage("advanced");
                }
            }
            if (nav == "account" && key != "account")
            {
                if (accPassEditing) accPass = cfg.password ?? "";
                accShowPass = false;
                accPassEditing = false;
                if (accPassInput != null && !accPassInput.IsDisposed) { accPassInput.UsePassword = true; accPassInput.Invalidate(); }
                DropCachedPage("account");
            }
            nav = key;
            SyncSidebarState();
            SwitchPage(false, false);
        }

        private SoftPanel NewPageHost()
        {
            SoftPanel pg = new SoftPanel();
            pg.BackColor = Theme.Bg;
            pg.AutoScroll = true;
            pg.Bounds = new Rectangle(24, 16, Math.Max(200, content.ClientSize.Width - 30), Math.Max(100, content.ClientSize.Height - 16));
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
            advFooter = null;
            if (key == "advanced")
            {
                pg.AutoScroll = false;
                SoftPanel scroll = new SoftPanel();
                scroll.BackColor = Theme.Bg;
                scroll.AutoScroll = true;
                scroll.Bounds = new Rectangle(0, 0, pg.ClientSize.Width, Math.Max(80, pg.ClientSize.Height - 58));
                scroll.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
                pg.Controls.Add(scroll);
                advFooter = new SoftPanel();
                advFooter.BackColor = Theme.Bg;
                advFooter.Bounds = new Rectangle(0, pg.ClientSize.Height - 58, pg.ClientSize.Width - 18, 58);
                advFooter.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
                pg.Controls.Add(advFooter);
                pageHost = scroll;
            }
            pageHost.AutoScrollPosition = new Point(0, 0);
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

        private void SwitchPage()
        {
            SwitchPage(false, false);
        }

        private void SwitchPage(bool force, bool skipAuto)
        {
            if (content == null || content.IsDisposed || content.Parent == null) { ShowMainView(); return; }
            SyncSidebarState();
            SoftPanel pg = GetOrBuildPage(nav, force);
            content.SuspendLayout();
            for (int i = 0; i < content.Controls.Count; i++)
            {
                Control c = content.Controls[i];
                bool on = (c == pg);
                if (c.Visible != on) c.Visible = on;
            }
            try { pg.BringToFront(); } catch { }
            content.ResumeLayout(false);
            if (!skipAuto && nav == "overview") AutoRefreshPingIfNeeded();
            if (!skipAuto && nav == "diag" && ShouldAutoStartDiagOnEnter()) RunDiagnostics();
            if ((nav == "diag" && diagRunning) || (nav == "overview" && pingBusy)) EnsureAnimTimer();
        }

        private void DropCachedPage(string key)
        {
            SoftPanel p;
            if (!pageCache.TryGetValue(key, out p)) return;
            pageCache.Remove(key);
            if (p != null)
            {
                try { if (content != null && !content.IsDisposed) content.Controls.Remove(p); } catch { }
                try { p.Dispose(); } catch { }
            }
        }

        private Control PageTarget()
        {
            return (pageHost != null) ? (Control)pageHost : content;
        }

        private int PageW()
        {
            Control t = PageTarget();
            int w = t.ClientSize.Width - 18; // reserve vertical scrollbar gutter
            return Math.Max(540, w);
        }

        private void SetPageHeight(int h)
        {
            if (pageHost != null)
            {
                try { pageHost.AutoScrollMinSize = new Size(0, h); } catch { }
            }
        }

        private void ClearPage()
        {
            ClearControls(PageTarget());
            if (pageHost != null) { try { pageHost.AutoScrollPosition = new Point(0, 0); } catch { } }
        }

        private DrawBox MakeCard(int x, int y, int w, int h)
        {
            DrawBox b = new DrawBox();
            b.Fill = Theme.Card;
            b.Border = Theme.Border;
            b.Radius = 12;
            b.BackColor = Theme.Bg;
            b.Bounds = new Rectangle(x, y, w, h);
            PageTarget().Controls.Add(b);
            return b;
        }

        private T Put<T>(T c, int x, int y, int w, int h, bool onCard) where T : Control
        {
            c.Bounds = new Rectangle(x, y, w, h);
            c.BackColor = onCard ? Theme.Card : Theme.Bg;
            PageTarget().Controls.Add(c);
            c.BringToFront();
            return c;
        }

        private Label LblOn(string text, float pt, FontStyle fs, Color col, int x, int y, int w, int h, ContentAlignment align, bool wrap, bool onCard)
        {
            Label l = new Label();
            l.Text = text ?? "";
            l.Font = Ui.F(pt, fs);
            l.ForeColor = col;
            l.BackColor = onCard ? Theme.Card : Theme.Bg;
            l.AutoSize = false;
            l.UseMnemonic = false;
            l.AutoEllipsis = !wrap;
            l.Bounds = new Rectangle(x, y, w, h);
            l.TextAlign = align;
            PageTarget().Controls.Add(l);
            l.BringToFront();
            return l;
        }

        private Label Lbl(string text, float pt, FontStyle fs, Color col, int x, int y, int w, int h, ContentAlignment align, bool wrap)
        {
            return LblOn(text, pt, fs, col, x, y, w, h, align, wrap, false);
        }

        private Label CardLbl(string text, float pt, FontStyle fs, Color col, int x, int y, int w, int h, ContentAlignment align, bool wrap)
        {
            return LblOn(text, pt, fs, col, x, y, w, h, align, wrap, true);
        }

        private FlatButton Btn(string text, BtnKind kind, float pt, EventHandler onClick)
        {
            FlatButton b = new FlatButton();
            b.Kind = kind;
            b.Text = text;
            b.AccessibleName = text;
            b.AccessibleRole = AccessibleRole.PushButton;
            b.Font = Ui.F(pt, FontStyle.Bold);
            b.Click += onClick;
            return b;
        }

        // ============================================================
        // 登录引导页
        // ============================================================
        private void ShowLoginView()
        {
            ShowLogin();
        }

        private void BuildLoginView()
        {
            loginScroll = new SoftPanel();
            loginScroll.BackColor = Theme.Bg;
            loginScroll.AutoScroll = true;
            loginScroll.Bounds = new Rectangle(0, 0, Math.Max(200, bodyHost.Width), Math.Max(100, bodyHost.Height));
            loginScroll.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            bodyHost.Controls.Add(loginScroll);

            int viewW = Math.Max(300, loginScroll.ClientSize.Width);
            int cardW = Math.Min(440, Math.Max(330, viewW - 48));
            int cardX = Math.Max(16, (viewW - cardW) / 2);
            int innerX = cardX + 28;
            int innerW = cardW - 56;
            int y = 32;

            DrawBox card = new DrawBox();
            card.Fill = Theme.Card;
            card.Border = Theme.Border;
            card.Radius = 12;
            card.BackColor = Theme.Bg;
            card.Bounds = new Rectangle(cardX, y, cardW, 520);
            loginScroll.Controls.Add(card);

            int cy = y + 26;

            // 校徽 + 应用名称
            DrawBox logo = new DrawBox();
            logo.Fill = Color.Empty;
            logo.Border = Color.Empty;
            logo.BackColor = Theme.Card;
            logo.Bounds = new Rectangle(cardX + (cardW - 52) / 2, cy, 52, 52);
            logo.PaintContent = delegate(Graphics g, Rectangle r)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Bitmap bmp = AppIcons.MainBitmap;
                if (bmp != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    if (Theme.Dark)
                    {
                        using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, 0, 0, 52, 52);
                    }
                    g.DrawImage(bmp, 4, 4, 44, 44);
                }
            };
            loginScroll.Controls.Add(logo);
            cy += 62;
            Label lTitle = new Label();
            lTitle.Text = "校园网自动登录";
            lTitle.Font = Ui.F(15F, FontStyle.Bold);
            lTitle.ForeColor = Theme.Text;
            lTitle.BackColor = Theme.Card;
            lTitle.TextAlign = ContentAlignment.MiddleCenter;
            lTitle.Bounds = new Rectangle(innerX, cy, innerW, 32);
            loginScroll.Controls.Add(lTitle);
            cy += 34;
            Label lSub = new Label();
            lSub.Text = "郑州轻工业大学";
            lSub.Font = Ui.F(Ui.PSmall);
            lSub.ForeColor = Theme.Muted;
            lSub.BackColor = Theme.Card;
            lSub.TextAlign = ContentAlignment.MiddleCenter;
            lSub.Bounds = new Rectangle(innerX, cy, innerW, 20);
            loginScroll.Controls.Add(lSub);
            cy += 34;

            // 学号
            Label lUser = LblPlain("学号 / 账号", innerX, cy, innerW, 20);
            cy += 22;
            UiInput inUser = new UiInput();
            inUser.Value = wUser;
            inUser.Bounds = new Rectangle(innerX, cy, innerW, 38);
            inUser.BackColor = Theme.Card;
            inUser.Box.TextChanged += delegate { wUser = inUser.Value; wErr = ""; UpdateWizardButton(); };
            loginScroll.Controls.Add(inUser);
            cy += 46;

            // 密码
            Label lPass = LblPlain("密码", innerX, cy, innerW, 20);
            cy += 22;
            UiInput inPass = new UiInput();
            inPass.Value = wPass;
            inPass.UsePassword = !wShowPass;
            inPass.Bounds = new Rectangle(innerX, cy, innerW - 58, 38);
            inPass.BackColor = Theme.Card;
            inPass.Box.TextChanged += delegate { wPass = inPass.Value; wErr = ""; UpdateWizardButton(); };
            loginScroll.Controls.Add(inPass);
            FlatButton eye = new FlatButton();
            eye.Kind = BtnKind.Ghost;
            eye.Text = wShowPass ? "隐藏" : "显示";
            eye.Font = Ui.F(Ui.PSmall, FontStyle.Regular);
            eye.Bounds = new Rectangle(innerX + innerW - 52, cy, 52, 38);
            eye.BackColor = Theme.Card;
            eye.Click += delegate { wShowPass = !wShowPass; ShowLogin(); };
            loginScroll.Controls.Add(eye);
            cy += 46;

            // 接入方式
            Label lMode = LblPlain("接入方式", innerX, cy, innerW, 20);
            cy += 22;
            UiSelect selMode = new UiSelect();
            selMode.SetItems(ModeLabels, ModeIndexOf(wMode));
            selMode.Bounds = new Rectangle(innerX, cy, innerW, 38);
            selMode.BackColor = Theme.Card;
            selMode.SelectedIndexChanged += delegate
            {
                wMode = ModeValues[Math.Max(0, Math.Min(ModeValues.Length - 1, selMode.SelectedIndex))];
                wErr = "";
                ShowLogin();
            };
            loginScroll.Controls.Add(selMode);
            cy += 46;

            // 运营商（自动模式保留 WiFi 回退配置；有线模式不需要）
            if (wMode == "wired")
            {
                Label lWiredOp = LblPlain("有线认证不使用运营商。", innerX, cy, innerW, 22);
                lWiredOp.ForeColor = Theme.Muted;
                lWiredOp.Font = Ui.F(Ui.PSmall);
                cy += 28;
            }
            else
            {
                Label lOp = LblPlain(wMode == "auto" ? "运营商（WiFi 回退时使用）" : "运营商", innerX, cy, innerW, 20);
                cy += 22;
                UiSelect selOp = new UiSelect();
                selOp.SetItems(OpLabels, OpIndexOf(wSuffix));
                selOp.Bounds = new Rectangle(innerX, cy, innerW, 38);
                selOp.BackColor = Theme.Card;
                selOp.SelectedIndexChanged += delegate
                {
                    wSuffix = OpSuffix[Math.Max(0, Math.Min(OpSuffix.Length - 1, selOp.SelectedIndex))];
                };
                loginScroll.Controls.Add(selOp);
                cy += 46;
            }

            // 网络环境状态行
            StatusLine netLine = new StatusLine();
            netLine.Tone = WizardHintTone();
            netLine.Text = WizardHintText();
            netLine.Bounds = new Rectangle(innerX, cy, innerW, 24);
            netLine.BackColor = Theme.Card;
            loginScroll.Controls.Add(netLine);
            cy += 34;

            // 选项（单行复选）
            CheckLine ckKeep = new CheckLine();
            ckKeep.Title = "登录后自动保持连接";
            ckKeep.Checked = wKeep;
            ckKeep.Enabled = !wBusy;
            ckKeep.Bounds = new Rectangle(innerX - 4, cy, innerW, 31);
            ckKeep.BackColor = Theme.Card;
            ckKeep.CheckedChanged += delegate { wKeep = ckKeep.Checked; UpdateWizardButton(); };
            loginScroll.Controls.Add(ckKeep);
            cy += 32;
            CheckLine ckAuto = new CheckLine();
            ckAuto.Title = "开机自动启动";
            ckAuto.Checked = wAuto;
            ckAuto.Enabled = !wBusy;
            ckAuto.Bounds = new Rectangle(innerX - 4, cy, innerW, 31);
            ckAuto.BackColor = Theme.Card;
            ckAuto.CheckedChanged += delegate { wAuto = ckAuto.Checked; };
            loginScroll.Controls.Add(ckAuto);
            cy += 38;

            // 错误提示（保留输入）
            if (!wBusy && !string.IsNullOrEmpty(wErr))
            {
                int eh = wErr.Length > 26 ? 52 : 34;
                Label lErr = new Label();
                lErr.Text = wErr;
                lErr.Font = Ui.F(Ui.PSmall);
                lErr.ForeColor = Theme.Err;
                lErr.BackColor = Theme.Card;
                lErr.UseMnemonic = false;
                lErr.AutoSize = false;
                lErr.Bounds = new Rectangle(innerX, cy, innerW, eh);
                loginScroll.Controls.Add(lErr);
                cy += eh + 10;
            }

            // 登录进行中状态行
            loginStatus = null;
            if (wBusy)
            {
                loginStatus = new StatusLine();
                loginStatus.Busy = true;
                loginStatus.Text = wMsg;
                loginStatus.SubText = wSub;
                loginStatus.Tick = animTick;
                loginStatus.Bounds = new Rectangle(innerX, cy, innerW, 46);
                loginStatus.BackColor = Theme.Card;
                loginScroll.Controls.Add(loginStatus);
                cy += 54;
            }

            btnWizard = new FlatButton();
            btnWizard.Kind = BtnKind.Primary;
            btnWizard.Font = Ui.F(Ui.PBody, FontStyle.Bold);
            btnWizard.Bounds = new Rectangle(innerX, cy, innerW, 42);
            btnWizard.BackColor = Theme.Card;
            btnWizard.Click += delegate { StartWizardLogin(); };
            loginScroll.Controls.Add(btnWizard);
            UpdateWizardButton();
            if (!wBusy && !string.IsNullOrEmpty(wErr))
            {
                // 错误信息已展示，按钮保持可提交
            }
            cy += 54;

            Label lFoot = new Label();
            lFoot.Text = "密码由当前 Windows 用户的系统加密保护。";
            lFoot.Font = Ui.F(Ui.PTiny);
            lFoot.ForeColor = Theme.Muted;
            lFoot.BackColor = Theme.Card;
            lFoot.TextAlign = ContentAlignment.MiddleCenter;
            lFoot.UseMnemonic = false;
            lFoot.AutoEllipsis = true;
            lFoot.Bounds = new Rectangle(innerX, cy, innerW, 18);
            loginScroll.Controls.Add(lFoot);
            cy += 28;

            card.Bounds = new Rectangle(cardX, y, cardW, cy - y);
            card.SendToBack();
            SetLoginScrollHeight(y + (cy - y) + 28);

            // 禁用所有输入当 busy
            if (wBusy)
            {
                inUser.Enabled = false;
                inPass.Enabled = false;
                eye.Enabled = false;
                selMode.Enabled = false;
                foreach (Control c in loginScroll.Controls)
                {
                    UiSelect us = c as UiSelect;
                    if (us != null) us.Enabled = false;
                }
            }

            if (wBusy) EnsureAnimTimer();
        }

        private void SetLoginScrollHeight(int h)
        {
            if (loginScroll != null && !loginScroll.IsDisposed)
                try { loginScroll.AutoScrollMinSize = new Size(0, h); } catch { }
        }

        private Label LblPlain(string text, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = Ui.F(Ui.PSmall, FontStyle.Bold);
            l.ForeColor = Theme.Text2;
            l.BackColor = Theme.Card;
            l.UseMnemonic = false;
            l.AutoSize = false;
            l.Bounds = new Rectangle(x, y, w, h);
            l.TextAlign = ContentAlignment.MiddleLeft;
            loginScroll.Controls.Add(l);
            return l;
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
                return wiredUp ? "已检测到有线网络，将直接认证" : "未检测到网线，请插入网线或改用其他接入方式";
            if (wMode == "wireless")
                return "将连接 WiFi「" + cfg.ssid + "」并认证";
            return wiredUp ? "已检测到有线网络，将优先使用有线认证" : "当前未检测到有线，将使用 WiFi「" + cfg.ssid + "」认证";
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

        private bool CanWizardSubmit()
        {
            return wUser != null && wUser.Trim().Length > 0 && !string.IsNullOrEmpty(wPass);
        }

        private void UpdateWizardButton()
        {
            if (btnWizard == null || btnWizard.IsDisposed) return;
            btnWizard.Enabled = CanWizardSubmit() && !wBusy;
            btnWizard.Text = wBusy ? "正在登录…" : (wKeep ? "登录并开启自动保持连接" : "登录（不自动保持连接）");
        }

        private void UpdateLoginBusyUi()
        {
            if (loginStatus != null && !loginStatus.IsDisposed)
            {
                loginStatus.Tick = animTick;
                loginStatus.Text = wMsg;
                loginStatus.SubText = wSub;
                loginStatus.Invalidate();
            }
            if (btnWizard != null && !btnWizard.IsDisposed)
            {
                btnWizard.Text = "正在登录…";
                btnWizard.Enabled = false;
            }
        }

        private void StartWizardLogin()
        {
            if (wBusy) return;
            if (!CanWizardSubmit())
            {
                wErr = "请先填写学号和密码";
                ShowLogin();
                return;
            }
            wErr = "";
            wMsg = "正在检测网络链路…";
            wSub = "检查网线、WiFi 与网卡状态";
            wBusy = true;
            ShowLogin();
            EnsureAnimTimer();
            Thread t = new Thread(WizardLoginWorker);
            t.IsBackground = true;
            t.Start();
        }

        private void WizardPhase(string msg, string sub)
        {
            wMsg = msg;
            wSub = sub;
            Ui.Post(this, delegate { if (wBusy) UpdateLoginBusyUi(); });
        }

        private void WizardFail(string msg)
        {
            wBusy = false;
            wErr = Logger.Redact(msg);
            wMsg = "";
            wSub = "";
            Ui.Post(this, delegate { ShowLogin(); });
        }

        private void WizardLoginWorker()
        {
            try
            {
                Thread.Sleep(300);
                string mode = wMode;
                NetAdapter ad;
                if (mode == "wireless") ad = NetUtil.PickAdapter("wireless");
                else if (mode == "wired") ad = NetUtil.PickAdapter("wired");
                else ad = NetUtil.PickAdapter("auto");

                if (ad == null)
                {
                    if (mode == "wired") WizardFail("未检测到有线网卡，请检查网线或改用其他接入方式");
                    else if (mode == "wireless") WizardFail("未检测到无线网卡，请改用有线或自动模式");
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

                AppConfig trial = cfg.Clone();
                trial.username = wUser.Trim();
                trial.password = wPass;
                Logger.SetSecrets(trial.username, trial.password);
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
                    string reason = m.Length > 0 ? Logger.Redact(m) : "请检查学号、密码与接入方式";
                    if (wireless && m.IndexOf("512") >= 0) reason = "账号仍在其他终端在线，请等待旧会话释放后重试";
                    WizardFail("认证失败：" + reason);
                    return;
                }

                WizardPhase("认证已提交，正在验证外网连通…", "稍等几秒，确认门户已放行外网访问");
                Thread.Sleep(2500);
                bool online = false;
                try { online = PortalClient.HasInternet(trial); } catch { }
                if (!online)
                {
                    Thread.Sleep(2500);
                    try { online = PortalClient.HasInternet(trial); } catch { }
                }
                if (!online)
                {
                    WizardFail(wireless ? "门户提示认证成功，但外网仍不可达：请检查运营商是否选对" : "门户提示认证成功，但外网仍不可达，请稍后重试");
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
            AppConfig draft = cfg.Clone();
            draft.username = wUser.Trim();
            draft.password = wPass;
            draft.accountSuffix = wSuffix;
            draft.netMode = wMode;
            draft.keepAlive = wKeep;
            draft.autoStart = wAuto;
            draft.ApplyDefaults();
            string serr;
            if (!cfg.TryCommit(draft, out serr))
            {
                wErr = "保存配置失败：" + serr;
                ShowLogin();
                return;
            }
            try
            {
                AutoStart.QueueApply(delegate(bool applied)
                {
                    if (!applied) Ui.Post(this, delegate { ToastAlways("自启设置已保存", "Windows 注册状态未确认，请查看日志。"); });
                });
            }
            catch { }
            daemon.Reload(cfg);
            if (cfg.keepAlive)
            {
                daemon.Start();
            }
            else
            {
                daemon.Stop();
                daemon.RequestCheck();
            }
            accLoaded = false;
            advTouched = false;
            view = "main";
            nav = "overview";
            ShowCurrentView();
            UpdateTrayIcon();
            Logger.Log("wizard login ok; link=" + (wireless ? "wifi" : "wired") + " mode=" + cfg.netMode);
            if (night) ToastAlways("校园网当前时段禁止上网", cfg.keepAlive ? "设置已保存，后台将定期尝试连接" : "设置已保存，网络恢复后请手动连接");
            else ToastAlways("校园网已登录", wireless ? "WiFi 认证成功，网络已连接" : "有线认证成功，网络已连接");
        }

        // ============================================================
        // 概览页
        // ============================================================
        private void BuildOverviewPage()
        {
            ClearPage();
            pingCard = null;
            btnPing = null;
            ovUpdated = null;
            int W = PageW();
            AppStatus st = StatusStore.Peek();
            string link = StatusLink(st);
            bool online = st.state == "online";

            Lbl("概览", Ui.PTitle, FontStyle.Bold, Theme.Text, 0, 0, W - 130, 36, ContentAlignment.MiddleLeft, false);
            ovUpdated = Lbl(UpdatedText(st), Ui.PSmall, FontStyle.Regular, Theme.Muted, 0, 38, W - 130, 18, ContentAlignment.MiddleLeft, false);
            FlatButton bCheck = Btn("检测连接", BtnKind.Ghost, Ui.PSmall, delegate { daemon.RequestCheck(); });
            bCheck.Enabled = st.state != "busy";
            Put(bCheck, W - 102, 8, 102, 36, false);

            int heroY = 68;
            int heroH = 162;
            string linkSnap = link;
            string ssid = cfg.ssid;
            string backup = ComputeBackupText(link);
            string modeLabel = ModeLabelOf(cfg.netMode);
            AppStatus stSnap = st;
            DrawBox hero = MakeCard(0, heroY, W, heroH);
            hero.PaintContent = delegate(Graphics g, Rectangle r) { PaintHero(g, r, stSnap, linkSnap, ssid, modeLabel, backup); };

            FlatButton bReauth = Btn("尝试连接", BtnKind.Primary, Ui.PSmall, delegate { daemon.RequestLogin(); });
            bReauth.Enabled = st.state != "busy";
            if (!online) Put(bReauth, W - 18 - 98, heroY + 18, 98, 36, true);
            else bReauth.Dispose();
            FlatButton bDiagJump = Btn("网络诊断", BtnKind.Ghost, Ui.PSmall, delegate { RequestNav("diag"); });
            Put(bDiagJump, W - 18 - 98, heroY + (online ? 18 : 62), 98, 36, true);

            int rowY = heroY + heroH + 14;
            int cardH = 144;
            int colW = (W - 14) / 2;
            int colW2 = W - colW - 14;

            // 左：自动保持连接
            MakeCard(0, rowY, colW, cardH);
            CardLbl("自动保持连接", Ui.PSection, FontStyle.Bold, Theme.Text, 18, rowY + 14, colW - 90, 24, ContentAlignment.MiddleLeft, false);
            ToggleSwitch swKeep = new ToggleSwitch();
            swKeep.Checked = cfg.keepAlive;
            swKeep.CheckedChanged += delegate { ApplyKeepAliveFromUi(swKeep); };
            Put(swKeep, colW - 18 - 44, rowY + 14, 44, 26, true);
            CardLbl("断线时自动恢复校园网连接。", Ui.PSmall, FontStyle.Regular, Theme.Muted, 18, rowY + 49, colW - 36, 24, ContentAlignment.MiddleLeft, false);
            StatusLine keepLine = new StatusLine();
            keepLine.Text = !cfg.keepAlive ? "已暂停" : (st.daemonRunning ? "后台运行中" : "正在启动守护");
            keepLine.Tone = !cfg.keepAlive ? "muted" : (st.daemonRunning ? "ok" : "warn");
            Put(keepLine, 18, rowY + 85, colW - 36, 24, true);

            // 右：网络延迟
            int rx = colW + 14;
            pingCard = MakeCard(rx, rowY, colW2, cardH);
            pingCard.PaintContent = delegate(Graphics g, Rectangle r) { PaintPingCard(g, r); };
            btnPing = Btn(pingBusy ? "测试中…" : (hasPingResult ? "重新测试" : "测试"), BtnKind.Subtle, Ui.PSmall, delegate { RunPingTest(); });
            btnPing.Enabled = !pingBusy;
            Put(btnPing, rx + colW2 - 18 - 84, rowY + 12, 84, 32, true);
            if (pingBusy) EnsureAnimTimer();
        }

        private string ComputeBackupText(string currentLink)
        {
            try
            {
                NetAdapter wired = null, wifi = null;
                foreach (NetAdapter a in NetUtil.ListAdapters())
                {
                    if (!a.IsWireless && wired == null && a.Up && !string.IsNullOrEmpty(a.IPv4)) wired = a;
                    if (a.IsWireless && wifi == null && a.Up && !string.IsNullOrEmpty(a.IPv4)) wifi = a;
                }
                if (currentLink == "wired" && wifi != null)
                {
                    string ss = NetUtil.GetWifiSsid();
                    return string.IsNullOrEmpty(ss) ? "另有无线链路（SSID 未知）" : "另有无线链路：" + ss;
                }
                if (currentLink == "wifi" && wired != null) return "另有有线链路";
            }
            catch { }
            return "";
        }

        private void PaintHero(Graphics g, Rectangle r, AppStatus st, string link, string ssid, string modeLabel, string backup)
        {
            string detail = st == null ? "" : (st.detail ?? "");
            bool online = st != null && st.state == "online";
            bool busy = st != null && st.state == "busy";
            bool night = st != null && st.state == "offline" && detail.IndexOf("禁止上网") >= 0;
            bool elsewhere = st != null && st.state == "offline" && (detail.IndexOf("其他终端") >= 0 || detail.IndexOf("仍在线于") >= 0);
            bool authFail = st != null && st.state == "offline" && detail.IndexOf("认证失败") >= 0;
            bool paused = st != null && detail.IndexOf("自动保持连接已暂停") >= 0;
            bool autoPaused = !cfg.keepAlive;

            string tone, title, sub;
            if (online)
            {
                tone = "ok"; title = cfg.keepAlive ? "网络已连接" : "上次检测：网络可达";
                sub = "";
            }
            else if (st != null && st.state == "uncertain")
            {
                tone = "warn"; title = "外网状态待验证"; sub = detail;
            }
            else if (busy)
            {
                tone = "warn"; title = detail.IndexOf("检测") >= 0 ? "正在检测网络" : "正在连接网络"; sub = detail == "正在检测连接…" ? "" : detail;
            }
            else if (paused)
            {
                tone = "muted"; title = "联网状态待检测"; sub = "可手动检测连接";
            }
            else if (night)
            {
                tone = "warn"; title = "当前时段禁止上网"; sub = SubFromDetail(detail);
            }
            else if (elsewhere)
            {
                tone = "warn"; title = "账号在其他终端在线"; sub = SubFromDetail(detail);
            }
            else if (authFail)
            {
                tone = "err"; title = "认证失败"; sub = SubFromDetail(detail);
            }
            else if (st != null && st.state == "offline")
            {
                tone = "err"; title = "当前未联网"; sub = detail.Length > 0 ? detail : "网络尚未认证";
            }
            else
            {
                tone = "muted"; title = "正在检测网络"; sub = "";
            }
            if (!string.IsNullOrEmpty(backup) && online) sub = backup;

            Color tc = Theme.TextOf(tone);
            using (SolidBrush b = new SolidBrush(Theme.SoftOf(tone))) g.FillEllipse(b, 20, 22, 40, 40);
            using (Pen p = new Pen(tc, 2.4f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                if (online) g.DrawLines(p, new PointF[] { new PointF(30, 42), new PointF(37, 49), new PointF(50, 35) });
                else { g.DrawLine(p, 40, 33, 40, 45); using (SolidBrush b = new SolidBrush(tc)) g.FillEllipse(b, 38.5f, 49, 3, 3); }
            }
            int textW = r.Width - 194;
            Ui.Txt(g, title, Ui.F(15F, FontStyle.Bold), Theme.Text, new Rectangle(72, 20, textW, 32), Ui.FL);
            if (!string.IsNullOrEmpty(sub))
                Ui.Txt(g, sub, Ui.F(Ui.PSmall), Theme.Text2, new Rectangle(72, 56, textW, 22), Ui.FL);
            using (Pen p = new Pen(Theme.Border, 1f)) g.DrawLine(p, 20, 108, r.Width - 20, 108);

            int colW = (r.Width - 40) / 3;
            string linkVal = st == null || string.IsNullOrEmpty(st.link) ? "—" : (link == "wired" ? "有线网络" : "无线 WiFi");
            string ipVal = string.IsNullOrEmpty(st == null ? "" : st.ip) ? "—" : st.ip;
            string[] labels = new string[] { "当前链路", "IP 地址", "接入方式" };
            string[] values = new string[] { linkVal, ipVal, modeLabel };
            for (int i = 0; i < 3; i++)
            {
                int x = 20 + i * colW;
                Ui.Txt(g, labels[i], Ui.F(Ui.PTiny), Theme.Muted, new Rectangle(x, 114, colW - 12, 16), Ui.FL);
                Ui.Txt(g, values[i], Ui.F(Ui.PBody, FontStyle.Bold), Theme.Text, new Rectangle(x, 131, colW - 12, 22), Ui.FL);
            }
        }

        private static string SubFromDetail(string detail)
        {
            if (string.IsNullOrEmpty(detail)) return "";
            int idx = detail.IndexOf('，');
            if (idx >= 0 && idx < detail.Length - 1) return detail.Substring(idx + 1).Trim();
            return detail;
        }

        private void PaintPingCard(Graphics g, Rectangle r)
        {
            Ui.Txt(g, "网络延迟", Ui.F(Ui.PSection, FontStyle.Bold), Theme.Text, new Rectangle(18, 14, 140, 24), Ui.FL);
            int colW = (r.Width - 36) / 3;
            string[] names = new string[] { "本机网关", "认证门户", "外网" };
            int[] vals = new int[] { pingGw, pingPortal, pingWeb };
            for (int i = 0; i < 3; i++)
            {
                int x = 18 + i * colW;
                Ui.Txt(g, names[i], Ui.F(Ui.PTiny), Theme.Muted, new Rectangle(x, 57, colW - 10, 16), Ui.FL);
                string vt;
                Color vc;
                if (pingBusy) { vt = "…"; vc = Theme.Accent; }
                else if (!hasPingResult) { vt = "--"; vc = Theme.Muted; }
                else if (vals[i] < 0) { vt = "超时"; vc = Theme.Err; }
                else
                {
                    vt = vals[i] + " ms";
                    vc = vals[i] <= 100 ? Theme.Ok : Theme.Warn;
                }
                Ui.Txt(g, vt, Ui.F(12F, FontStyle.Bold), vc, new Rectangle(x, 76, colW - 10, 26), Ui.FL);
            }
            string foot;
            Color fc;
            if (pingBusy)
            {
                foot = "正在测试延迟…";
                fc = Theme.Accent;
                // 小型旋转指示
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float ang = (animTick * 36f) % 360f;
                using (Pen p = new Pen(Theme.Accent, 1.8f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(p, 18, r.Height - 30, 12, 12, ang, 110);
                }
                g.SmoothingMode = old;
                Ui.Txt(g, foot, Ui.F(Ui.PSmall), fc, new Rectangle(36, r.Height - 34, r.Width - 130, 20), Ui.FL);
            }
            else
            {
                foot = "检测时间：" + (lastPingAtUtc == DateTime.MinValue ? "尚未检测" : FormatAge(lastPingAtUtc));
                fc = Theme.Muted;
                Ui.Txt(g, foot, Ui.F(Ui.PSmall), fc, new Rectangle(18, r.Height - 34, r.Width - 36, 20), Ui.FL);
            }
        }

        private void AutoRefreshPingIfNeeded()
        {
            if (view != "main" || nav != "overview" || pingBusy || !IsHandleCreated) return;
            RefreshCurrentEnv();
            if (pingEnvKey != curEnvKey || lastPingAtUtc == DateTime.MinValue || (DateTime.UtcNow - lastPingAtUtc).TotalSeconds >= PingRefreshWindowSec)
                RunPingTest();
        }

        private void RunPingTest()
        {
            if (pingBusy) return;
            pingBusy = true;
            RefreshCurrentEnv();
            string startedEnv = curEnvKey;
            UpdatePingButton();
            InvalidatePing();
            EnsureAnimTimer();
            bool wired = curEnvLink == "wired";
            string alias = curEnvAlias == "—" ? "" : curEnvAlias;
            PortalSite site = PortalClient.SiteFor(cfg, wired);
            string portalHost = "";
            try { portalHost = new Uri(site.Portal).Host; } catch { }
            Thread t = new Thread(delegate()
            {
                int g = -1, p = -1, w = -1;
                try
                {
                    string gw = string.IsNullOrEmpty(alias) ? "" : NetUtil.GetGateway(alias);
                    g = string.IsNullOrEmpty(gw) ? -1 : NetDiag.PingMs(gw, 1200);
                    p = string.IsNullOrEmpty(portalHost) ? -1 : NetDiag.PingMs(portalHost, 1200);
                    w = NetDiag.PingMs("www.baidu.com", 1500);
                    if (w < 0) w = NetDiag.PingMs("223.5.5.5", 1500);
                }
                catch { }
                Ui.Post(this, delegate
                {
                    RefreshCurrentEnv();
                    pingBusy = false;
                    hasPingResult = startedEnv == curEnvKey;
                    if (hasPingResult)
                    {
                        pingGw = g; pingPortal = p; pingWeb = w;
                        pingEnvKey = startedEnv;
                        lastPingAtUtc = DateTime.UtcNow;
                    }
                    else lastPingAtUtc = DateTime.MinValue;
                    UpdatePingButton();
                    InvalidatePing();
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void UpdatePingButton()
        {
            if (btnPing == null || btnPing.IsDisposed) return;
            btnPing.Text = pingBusy ? "测试中…" : (hasPingResult ? "重新测试" : "测试");
            btnPing.Enabled = !pingBusy;
            btnPing.Invalidate();
        }

        private void InvalidatePing()
        {
            if (pingCard != null && !pingCard.IsDisposed) pingCard.Invalidate();
        }

        private void ApplyKeepAliveFromUi(ToggleSwitch sw)
        {
            bool on = sw.Checked;
            string err;
            if (!WriteConfig(delegate(AppConfig d) { d.keepAlive = on; }, out err))
            {
                sw.Checked = !on;
                sw.Invalidate();
                ToastAlways("保存失败", err);
                return;
            }
            if (cfg.autoStart)
                AutoStart.QueueApply(delegate(bool applied)
                {
                    if (!applied) Ui.Post(this, delegate { ToastAlways("设置已保存", "看门狗注册状态未确认，请查看日志。"); });
                });
            if (on)
            {
                daemon.Start();
                daemon.RequestLogin();
                ToastAlways("自动保持连接：已开启", "后台将继续自动检测并重连");
            }
            else
            {
                daemon.Stop();
                ToastAlways("自动保持连接：已暂停", "自动重连已停止，可手动检测或重新认证");
            }
            SyncSidebarState();
            RebuildCurrentPage(true);
        }

        // ============================================================
        // 账号与网络页
        // ============================================================
        private void ReloadAccFromCfg()
        {
            accUser = cfg.username ?? "";
            accPass = cfg.password ?? "";
            accMode = (cfg.netMode == "wired" || cfg.netMode == "wireless") ? cfg.netMode : "auto";
            accSuffix = cfg.accountSuffix ?? "@zzulis";
            accLoaded = true;
            accError = "";
            accShowPass = false;
            accPassEditing = false;
        }

        private bool AccDirty()
        {
            if (!accLoaded) return false;
            // Clearing the box on focus is a transient state: the saved password is
            // still in effect until the user types a non-empty replacement.
            string passDraft = (accPassEditing && string.IsNullOrEmpty(accPass)) ? (cfg.password ?? "") : (accPass ?? "");
            return (accUser ?? "").Trim() != (cfg.username ?? "")
                || passDraft != (cfg.password ?? "")
                || accMode != cfg.netMode
                || (accMode != "wired" && accSuffix != cfg.accountSuffix);
        }

        private bool ValidateAccDraft(out string err)
        {
            err = "";
            if (string.IsNullOrEmpty((accUser ?? "").Trim())) { err = "请输入学号或账号"; return false; }
            if (string.IsNullOrEmpty(accPass)) { err = "请输入密码"; return false; }
            return true;
        }

        private void ResetAccDraft()
        {
            accLoaded = false;
            accError = "";
            ReloadAccFromCfg();
            accLoaded = false;
        }

        private bool SaveAccountChanges()
        {
            string err;
            if (!ValidateAccDraft(out err))
            {
                accError = err;
                UpdateAccUi();
                return false;
            }
            AppConfig draft = cfg.Clone();
            draft.username = (accUser ?? "").Trim();
            draft.password = accPass ?? "";
            draft.netMode = accMode;
            draft.accountSuffix = accSuffix;
            draft.ApplyDefaults();
            string serr;
            if (!cfg.TryCommit(draft, out serr))
            {
                accError = "保存失败：" + serr;
                UpdateAccUi();
                return false;
            }
            bool wasRunning = daemon.IsRunning;
            daemon.Reload(cfg);
            accUser = cfg.username;
            accPass = cfg.password;
            accMode = cfg.netMode;
            accSuffix = cfg.accountSuffix;
            accLoaded = true;
            accError = "";
            accPassEditing = false;
            accShowPass = false;
            SyncAccPassEditor();
            if (wasRunning) daemon.RequestLogin();
            UpdateAccUi();
            SyncSidebarState();
            ToastAlways("设置已保存", wasRunning ? "已按新设置重新检测网络" : "自动保持连接已暂停，可在概览手动重新认证");
            return true;
        }

        private void SyncAccPassEditor()
        {
            if (accPassInput == null || accPassInput.IsDisposed) return;
            accPassInput.Enabled = true;
            if (!accPassEditing)
            {
                string saved = accPass ?? "";
                if (accPassInput.Value != saved) accPassInput.Value = saved;
                accPassInput.UsePassword = true;
                accPassInput.Placeholder = "";
            }
            else
            {
                accPassInput.UsePassword = !accShowPass;
                accPassInput.Placeholder = string.IsNullOrEmpty(accPassInput.Value) ? "请输入新密码" : "";
            }
            accPassInput.Invalidate();
            if (accPassEye != null && !accPassEye.IsDisposed)
            {
                accPassEye.Text = (accPassEditing && accShowPass) ? "隐藏" : "显示";
                accPassEye.Enabled = accPassEditing;
                accPassEye.Invalidate();
            }
        }

        private void UpdateAccUi()
        {
            bool dirty = AccDirty();
            string err;
            bool valid = ValidateAccDraft(out err);
            if (accUserInput != null && !accUserInput.IsDisposed)
            {
                accUserInput.Invalid = dirty && string.IsNullOrEmpty((accUser ?? "").Trim());
                accUserInput.Invalidate();
            }
            if (accPassInput != null && !accPassInput.IsDisposed)
            {
                accPassInput.Invalid = dirty && string.IsNullOrEmpty(accPass);
                accPassInput.Invalidate();
            }
            if (accSaveBtn != null && !accSaveBtn.IsDisposed)
            {
                accSaveBtn.Enabled = dirty && valid;
            }
            if (accDiscardBtn != null && !accDiscardBtn.IsDisposed)
            {
                accDiscardBtn.Enabled = dirty;
            }
            if (accStatusLabel != null && !accStatusLabel.IsDisposed)
            {
                if (!string.IsNullOrEmpty(accError))
                {
                    accStatusLabel.Text = accError;
                    accStatusLabel.ForeColor = Theme.Err;
                }
                else if (dirty)
                {
                    accStatusLabel.Text = "有未保存的更改";
                    accStatusLabel.ForeColor = Theme.Warn;
                }
                else
                {
                    accStatusLabel.Text = "所有更改已保存";
                    accStatusLabel.ForeColor = Theme.Muted;
                }
            }
        }

        private void ToggleAccOperatorVisibility()
        {
            bool wired = accMode == "wired";
            if (accOpLabel != null && !accOpLabel.IsDisposed) accOpLabel.Visible = !wired;
            if (accOpSelect != null && !accOpSelect.IsDisposed) accOpSelect.Visible = !wired;
            if (accOpNote != null && !accOpNote.IsDisposed) accOpNote.Visible = wired;
            if (accOpLabel != null && !accOpLabel.IsDisposed) accOpLabel.Text = accMode == "wireless" ? "运营商" : "运营商（WiFi 回退时使用）";
            if (accModeNote != null && !accModeNote.IsDisposed)
                accModeNote.Text = accMode == "wired" ? "仅使用有线网络认证。" : (accMode == "wireless" ? "使用 WiFi " + cfg.ssid + " 认证。" : "有线优先，断开后尝试 WiFi。");
        }

        private void BuildAccountPage()
        {
            ClearPage();
            accUserInput = null; accPassInput = null; accOpSelect = null; accModeSeg = null;
            accOpLabel = null; accOpNote = null; accStatusLabel = null; accSaveBtn = null; accDiscardBtn = null; accPassEye = null;
            if (!AccDirty() || !accLoaded) ReloadAccFromCfg();
            int W = PageW();

            Lbl("账号与网络", Ui.PTitle, FontStyle.Bold, Theme.Text, 0, 0, 300, 36, ContentAlignment.MiddleLeft, false);

            int y1 = 52;
            int h1 = 278;
            MakeCard(0, y1, W, h1);
            CardLbl("账号信息", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y1 + 14, 200, 24, ContentAlignment.MiddleLeft, false);

            CardLbl("学号 / 账号", Ui.PSmall, FontStyle.Bold, Theme.Text2, 18, y1 + 50, 220, 18, ContentAlignment.MiddleLeft, false);
            accUserInput = new UiInput();
            accUserInput.Value = accUser;
            Put(accUserInput, 18, y1 + 70, W - 36, 38, true);
            accUserInput.Box.TextChanged += delegate { accUser = accUserInput.Value; accError = ""; UpdateAccUi(); };

            CardLbl("密码", Ui.PSmall, FontStyle.Bold, Theme.Text2, 18, y1 + 122, 220, 18, ContentAlignment.MiddleLeft, false);
            accPassInput = new UiInput();
            accPassInput.UsePassword = true;
            Put(accPassInput, 18, y1 + 142, W - 36 - 62, 38, true);
            accPassInput.Box.TextChanged += delegate
            {
                if (!accPassEditing) return;
                accPass = accPassInput.Value;
                if (string.IsNullOrEmpty(accPass)) accShowPass = false;
                accPassInput.UsePassword = !accShowPass;
                accPassInput.Placeholder = string.IsNullOrEmpty(accPass) ? "请输入新密码" : "";
                accPassInput.Invalidate();
                if (accPassEye != null && !accPassEye.IsDisposed)
                {
                    accPassEye.Text = accShowPass ? "隐藏" : "显示";
                    accPassEye.Enabled = accPassEditing;
                    accPassEye.Invalidate();
                }
                accError = "";
                UpdateAccUi();
            };
            accPassInput.Box.GotFocus += delegate
            {
                if (accPassEditing) return;
                // Saved password is shown only as masked dots. Focusing the box clears
                // the dots so the user can type a fresh password; the saved value stays
                // intact in cfg until a non-empty edit is saved.
                accPassEditing = true;
                accShowPass = false;
                accPass = "";
                accPassInput.Value = "";
                accError = "";
                SyncAccPassEditor();
                UpdateAccUi();
            };
            accPassInput.Box.LostFocus += delegate
            {
                if (!accPassEditing) return;
                if (string.IsNullOrEmpty(accPassInput.Value))
                {
                    // Left empty: restore the saved password dots and lock Show again.
                    accPassEditing = false;
                    accShowPass = false;
                    accPass = cfg.password ?? "";
                    accError = "";
                    SyncAccPassEditor();
                    UpdateAccUi();
                    return;
                }
            };
            accPassEye = Btn("显示", BtnKind.Ghost, Ui.PSmall, delegate { });
            accPassEye.Click += delegate
            {
                if (!accPassEditing || accPassInput == null || accPassInput.IsDisposed) return;
                if (string.IsNullOrEmpty(accPassInput.Value)) return;
                accShowPass = !accShowPass;
                accPassInput.UsePassword = !accShowPass;
                accPassInput.Invalidate();
                accPassEye.Text = accShowPass ? "隐藏" : "显示";
                accPassEye.Invalidate();
            };
            Put(accPassEye, W - 18 - 54, y1 + 142, 54, 38, true);
            SyncAccPassEditor();

            accOpLabel = CardLbl("运营商（WiFi 回退时使用）", Ui.PSmall, FontStyle.Bold, Theme.Text2, 18, y1 + 194, 300, 18, ContentAlignment.MiddleLeft, false);
            accOpSelect = new UiSelect();
            accOpSelect.SetItems(OpLabels, OpIndexOf(accSuffix));
            Put(accOpSelect, 18, y1 + 214, W - 36, 38, true);
            accOpSelect.SelectedIndexChanged += delegate
            {
                accSuffix = OpSuffix[Math.Max(0, Math.Min(OpSuffix.Length - 1, accOpSelect.SelectedIndex))];
                accError = "";
                UpdateAccUi();
            };
            accOpNote = CardLbl("有线认证不使用运营商，原 WiFi 运营商配置会保留。", Ui.PSmall, FontStyle.Regular, Theme.Muted, 18, y1 + 220, W - 36, 24, ContentAlignment.MiddleLeft, false);
            ToggleAccOperatorVisibility();

            int y2 = y1 + h1 + 14;
            int h2 = 120;
            MakeCard(0, y2, W, h2);
            CardLbl("网络接入方式", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y2 + 14, 240, 24, ContentAlignment.MiddleLeft, false);
            accModeSeg = new SegControl();
            accModeSeg.SetItems(new string[] { "自动（优先有线）", "有线", "无线 WiFi" }, ModeIndexOf(accMode));
            accModeSeg.SelectedChanged += delegate
            {
                accMode = ModeValues[Math.Max(0, Math.Min(ModeValues.Length - 1, accModeSeg.SelectedIndex))];
                accError = "";
                ToggleAccOperatorVisibility();
                UpdateAccUi();
            };
            Put(accModeSeg, 18, y2 + 46, accModeSeg.Width, 36, true);
            accModeNote = CardLbl(accMode == "wired" ? "仅使用网线认证，不依赖 WiFi。" : (accMode == "wireless" ? "仅使用 WiFi 认证，连接 " + cfg.ssid + " 后走无线门户。" : "有线优先；拔掉网线后自动切换到 WiFi 并认证。"), Ui.PSmall, FontStyle.Regular, Theme.Muted, 18, y2 + 90, W - 36, 18, ContentAlignment.MiddleLeft, false);

            int y3 = y2 + h2 + 14;
            int h3 = 102;
            MakeCard(0, y3, W, h3);
            CardLbl("启动设置", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y3 + 14, 240, 24, ContentAlignment.MiddleLeft, false);
            CardLbl("开机自动启动", Ui.PBody, FontStyle.Regular, Theme.Text, 18, y3 + 44, W - 100, 22, ContentAlignment.MiddleLeft, false);
            CardLbl("登录 Windows 后自动运行；自动保持连接开启时包含看门狗。", Ui.PSmall, FontStyle.Regular, Theme.Muted, 18, y3 + 68, W - 36, 18, ContentAlignment.MiddleLeft, false);
            ToggleSwitch tgAuto = new ToggleSwitch();
            tgAuto.Checked = cfg.autoStart;
            tgAuto.CheckedChanged += delegate
            {
                bool on = tgAuto.Checked;
                string err;
                if (!WriteConfig(delegate(AppConfig d) { d.autoStart = on; }, out err))
                {
                    tgAuto.Checked = !on;
                    tgAuto.Invalidate();
                    ToastAlways("保存失败", err);
                    return;
                }
                AutoStart.QueueApply(delegate(bool applied)
                {
                    if (!applied) Ui.Post(this, delegate { ToastAlways("自启设置已保存", "Windows 注册状态未确认，请查看日志。"); });
                });
            };
            Put(tgAuto, W - 18 - 44, y3 + 40, 44, 26, true);

            int yAct = y3 + h3 + 14;
            accStatusLabel = Lbl("", Ui.PSmall, FontStyle.Regular, Theme.Muted, 0, yAct + 7, W - 220, 22, ContentAlignment.MiddleLeft, false);
            accDiscardBtn = Btn("放弃", BtnKind.Ghost, Ui.PSmall, delegate
            {
                ResetAccDraft();
                RebuildCurrentPage(true);
            });
            Put(accDiscardBtn, W - 18 - 108 - 78, yAct, 78, 36, false);
            accSaveBtn = Btn("保存更改", BtnKind.Primary, Ui.PSmall, delegate { SaveAccountChanges(); });
            Put(accSaveBtn, W - 18 - 108, yAct, 108, 36, false);

            SetPageHeight(yAct + 36 + 16);
            ToggleAccOperatorVisibility();
            UpdateAccUi();
        }

        // ============================================================
        // 通知页
        // ============================================================
        private void BuildNotifyPage()
        {
            ClearPage();
            notifyCooldownInput = null;
            notifyCooldownErrLabel = null;
            notifyTestHint = null;
            if (notifyCooldownText == null) notifyCooldownText = cfg.notifyCooldownSec.ToString();
            int W = PageW();

            Lbl("通知", Ui.PTitle, FontStyle.Bold, Theme.Text, 0, 0, 300, 36, ContentAlignment.MiddleLeft, false);

            int y1 = 48, h1 = 288;
            MakeCard(0, y1, W, h1);
            CardLbl("通知总开关", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y1 + 14, 260, 24, ContentAlignment.MiddleLeft, false);
            
            ToggleSwitch tgAll = new ToggleSwitch();
            tgAll.Checked = cfg.notifyEnabled;
            tgAll.CheckedChanged += delegate
            {
                bool on = tgAll.Checked;
                string err;
                if (!WriteConfig(delegate(AppConfig d) { d.notifyEnabled = on; }, out err))
                {
                    tgAll.Checked = !on;
                    tgAll.Invalidate();
                    ToastAlways("保存失败", err);
                    return;
                }
                SyncSidebarState();
                RebuildCurrentPage(true);
            };
            Put(tgAll, W - 18 - 44, y1 + 14, 44, 26, true);

            int y2 = y1 + 43;
            CardLbl("提醒事件", Ui.PSmall, FontStyle.Bold, Theme.Text2, 18, y2, 240, 22, ContentAlignment.MiddleLeft, false);
            string[] kinds = new string[] { "online", "offline", "login-fail", "night-ban", "wifi-connected" };
            string[] titles = new string[] { "登录成功 / 网络恢复", "掉线 / 被挤下线", "多次认证失败", "夜间禁网时段", "WiFi 自动重连" };
            bool[] vals = new bool[] { cfg.notifyOnline, cfg.notifyOffline, cfg.notifyFail, cfg.notifyNight, cfg.notifyWifi };
            bool master = cfg.notifyEnabled;
            for (int i = 0; i < kinds.Length; i++)
            {
                CheckLine ck = new CheckLine();
                ck.Title = titles[i];
                ck.Checked = vals[i];
                ck.Enabled = master;
                string kind = kinds[i];
                ck.CheckedChanged += delegate { if (!SetNotifyKind(kind, ck.Checked)) { ck.Checked = !ck.Checked; ck.Invalidate(); } };
                Put(ck, 14, y2 + 25 + i * 30, W - 28, 29, true);
            }
            Panel div = new Panel();
            div.BackColor = Theme.Border;
            div.Bounds = new Rectangle(18, y2 + 181, W - 36, 1);
            PageTarget().Controls.Add(div);
            div.BringToFront();
            CheckLine ckSound = new CheckLine();
            ckSound.Title = "提示音";
            ckSound.Checked = cfg.notifySound;
            ckSound.Enabled = master;
            ckSound.CheckedChanged += delegate
            {
                string err;
                if (!WriteConfig(delegate(AppConfig d) { d.notifySound = ckSound.Checked; }, out err))
                {
                    ckSound.Checked = !ckSound.Checked;
                    ckSound.Invalidate();
                    ToastAlways("保存失败", err);
                }
            };
            Put(ckSound, 14, y2 + 193, W - 28, 31, true);

            int y3 = y1 + h1 + 14;
            int h3 = 158;
            MakeCard(0, y3, W, h3);
            CardLbl("同类通知冷却（秒）", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y3 + 14, 300, 24, ContentAlignment.MiddleLeft, false);
            CardLbl("相同提醒的最短间隔（0–86400 秒）。", Ui.PSmall, FontStyle.Regular, Theme.Muted, 18, y3 + 42, W - 160, 20, ContentAlignment.MiddleLeft, false);
            notifyCooldownInput = new UiInput();
            notifyCooldownInput.DigitsOnly = true;
            notifyCooldownInput.Value = notifyCooldownText;
            notifyCooldownInput.Enabled = master;
            Put(notifyCooldownInput, W - 18 - 108, y3 + 22, 108, 38, true);
            notifyCooldownInput.Box.TextChanged += delegate
            {
                notifyCooldownText = notifyCooldownInput.Value;
                notifyCooldownError = "";
                if (notifyCooldownErrLabel != null && !notifyCooldownErrLabel.IsDisposed) notifyCooldownErrLabel.Text = "";
                notifyCooldownInput.Invalid = false;
                notifyCooldownInput.Invalidate();
            };
            notifyCooldownInput.Box.LostFocus += delegate { ApplyNotifyCooldownDraft(); };
            notifyCooldownInput.Box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.Handled = true; e.SuppressKeyPress = true; ApplyNotifyCooldownDraft(); }
            };
            notifyCooldownErrLabel = CardLbl("", Ui.PTiny, FontStyle.Regular, Theme.Err, 18, y3 + 76, W - 36, 18, ContentAlignment.MiddleLeft, false);

            int y4 = y3 + 92;
            FlatButton bTest = Btn("发送测试通知", BtnKind.Ghost, Ui.PSmall, delegate { SendTestNotification(); });
            Put(bTest, 18, y4 + 8, 132, 38, true);
            notifyTestHint = CardLbl("", Ui.PSmall, FontStyle.Regular, Theme.Muted, 166, y4 + 7, W - 184, 42, ContentAlignment.TopLeft, true);

            SetPageHeight(y3 + h3 + 16);
        }

        private bool SetNotifyKind(string kind, bool v)
        {
            string err;
            if (!WriteConfig(delegate(AppConfig d)
            {
                if (kind == "online") d.notifyOnline = v;
                else if (kind == "offline") d.notifyOffline = v;
                else if (kind == "login-fail") d.notifyFail = v;
                else if (kind == "night-ban") d.notifyNight = v;
                else if (kind == "wifi-connected") d.notifyWifi = v;
            }, out err))
            {
                ToastAlways("保存失败", err);
                return false;
            }
            return true;
        }

        private void ApplyNotifyCooldownDraft()
        {
            if (notifyCooldownInput == null || notifyCooldownInput.IsDisposed) return;
            string raw = (notifyCooldownInput.Value ?? "").Trim();
            int v;
            bool ok = int.TryParse(raw, out v) && v >= 0 && v <= 86400;
            if (!ok)
            {
                notifyCooldownError = "请输入 0–86400 的整数秒";
                notifyCooldownInput.Invalid = true;
                notifyCooldownInput.Invalidate();
                if (notifyCooldownErrLabel != null && !notifyCooldownErrLabel.IsDisposed) notifyCooldownErrLabel.Text = notifyCooldownError;
                return;
            }
            if (v == cfg.notifyCooldownSec)
            {
                notifyCooldownError = "";
                notifyCooldownInput.Invalid = false;
                notifyCooldownInput.Invalidate();
                if (notifyCooldownErrLabel != null && !notifyCooldownErrLabel.IsDisposed) notifyCooldownErrLabel.Text = "";
                return;
            }
            string err;
            if (!WriteConfig(delegate(AppConfig d) { d.notifyCooldownSec = v; }, out err))
            {
                notifyCooldownError = "保存失败：" + err;
                notifyCooldownInput.Invalid = true;
                notifyCooldownInput.Invalidate();
                if (notifyCooldownErrLabel != null && !notifyCooldownErrLabel.IsDisposed) notifyCooldownErrLabel.Text = notifyCooldownError;
                return;
            }
            notifyCooldownError = "";
            notifyCooldownText = cfg.notifyCooldownSec.ToString();
            notifyCooldownInput.Invalid = false;
            notifyCooldownInput.Invalidate();
            if (notifyCooldownErrLabel != null && !notifyCooldownErrLabel.IsDisposed) notifyCooldownErrLabel.Text = "";
            
        }

        private void SendTestNotification()
        {
            bool sent = false;
            try { sent = Notifier.NotifyTest("校园网自动登录", "测试通知：通知通道工作正常"); } catch { }
            if (sent && cfg.notifySound) { try { System.Media.SystemSounds.Asterisk.Play(); } catch { } }
            if (notifyTestHint != null && !notifyTestHint.IsDisposed)
            {
                notifyTestHint.Text = sent
                    ? "已发送测试通知，请查看屏幕右下角（若未显示，请检查系统专注模式或通知权限）。"
                    : "发送失败：托盘尚未就绪，请稍后重试。";
                notifyTestHint.ForeColor = sent ? Theme.Ok : Theme.Err;
            }
        }

        // ============================================================
        // 网络诊断页
        // ============================================================
        private void RefreshCurrentEnv()
        {
            AppStatus st = StatusStore.Peek();
            string link = StatusLink(st);
            bool wired = link == "wired";
            NetAdapter actual = NetUtil.PickAdapter(cfg.netMode);
            if (actual != null && actual.Up && !string.IsNullOrEmpty(actual.IPv4))
            {
                link = actual.IsWireless ? "wifi" : "wired";
                wired = !actual.IsWireless;
            }
            else if (actual == null || !actual.Up || string.IsNullOrEmpty(actual.IPv4)) link = "unknown";
            string ip = actual != null && actual.Up ? (actual.IPv4 ?? "") : "";
            string portal = wired ? cfg.portalWired : cfg.portal;
            string portalHost = portal;
            try { portalHost = new Uri(portal).Host; } catch { }
            string alias = "";
            try { alias = actual != null && actual.Up ? actual.Name : ""; } catch { }
            string gw = "";
            try { if (!string.IsNullOrEmpty(alias)) gw = NetUtil.GetGateway(alias); } catch { }
            string ssid = "";
            if (link == "wifi")
            {
                try { ssid = NetUtil.GetWifiSsid(alias); } catch { }
            }
            curEnvLink = link;
            curEnvIp = ip;
            curEnvPortal = portalHost;
            curEnvAlias = string.IsNullOrEmpty(alias) ? "—" : alias;
            curEnvGw = string.IsNullOrEmpty(gw) ? "—" : gw;
            curEnvSsid = link == "wifi" && !string.IsNullOrEmpty(ssid) ? ssid : "—";
            curEnvKey = link + "|" + ip + "|" + curEnvAlias + "|" + curEnvGw + "|" + curEnvSsid + "|" + portalHost;
            curEnvDesc = (link == "wired" ? "有线" : (link == "wifi" ? "WiFi " + curEnvSsid : "无可用链路")) + " · " + (string.IsNullOrEmpty(ip) ? "无 IP" : ip) + " · " + portalHost;
            diagPlaceholder = NetDiag.CreateRows(wired);
        }

        private bool DiagEnvMismatch()
        {
            return diagEnvKey.Length > 0 && curEnvKey.Length > 0 && diagEnvKey != curEnvKey;
        }

        private void BuildDiagPage()
        {
            ClearPage();
            diagCanvas = null;
            btnDiag = null;
            RefreshCurrentEnv();
            int W = PageW();
            Lbl("网络诊断", Ui.PTitle, FontStyle.Bold, Theme.Text, 0, 0, 300, 36, ContentAlignment.MiddleLeft, false);
            btnDiag = Btn("开始测试", BtnKind.Primary, Ui.PSmall, delegate
            {
                if (diagRunning)
                {
                    diagCancelRequested = true;
                    UpdateDiagButton();
                    InvalidateDiag();
                }
                else RunDiagnostics();
            });
            Put(btnDiag, W - 118, 2, 118, 36, false);
            FlatButton details = Btn(diagDetailsExpanded ? "收起网络详情" : "网络详情", BtnKind.Ghost, Ui.PSmall, delegate
            {
                diagDetailsExpanded = !diagDetailsExpanded;
                RebuildCurrentPage(true);
            });
            Put(details, W - 238, 2, 108, 36, false);
            UpdateDiagButton();

            int canvasH = diagDetailsExpanded ? 648 : 494;
            diagCanvas = new DrawBox();
            diagCanvas.Fill = Color.Empty;
            diagCanvas.Border = Color.Empty;
            diagCanvas.Radius = 0;
            diagCanvas.BackColor = Theme.Bg;
            diagCanvas.Bounds = new Rectangle(0, 48, W, canvasH);
            diagCanvas.PaintContent = delegate(Graphics g, Rectangle r) { PaintDiagCanvas(g, r); };
            PageTarget().Controls.Add(diagCanvas);
            SetPageHeight(48 + canvasH + 16);
            if (diagRunning) EnsureAnimTimer();
        }

        private void UpdateDiagButton()
        {
            if (btnDiag == null || btnDiag.IsDisposed) return;
            if (diagRunning)
            {
                btnDiag.Kind = BtnKind.Ghost;
                btnDiag.Text = diagCancelRequested ? "正在取消…" : "取消测试";
                btnDiag.Enabled = !diagCancelRequested;
            }
            else
            {
                btnDiag.Kind = BtnKind.Primary;
                btnDiag.Text = diagState == "idle" ? "开始测试" : "重新测试";
                btnDiag.Enabled = true;
            }
            btnDiag.Invalidate();
        }

        private void InvalidateDiag()
        {
            if (diagCanvas != null && !diagCanvas.IsDisposed) diagCanvas.Invalidate();
        }

        private void PaintDiagCanvas(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int W = r.Width;
            bool mismatch = DiagEnvMismatch();
            List<DiagRow> source = diagRows.Count >= 8 ? diagRows : diagPlaceholder;
            List<DiagRow> rows = NetDiag.Snapshot(source);
            Ui.Card(g, new Rectangle(0, 0, W, 96));
            string title, sub, tone;
            if (diagRunning)
            {
                int done = 0; string cur = "";
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].State == 2) done++;
                    else if (rows[i].State == 1 && cur.Length == 0) cur = rows[i].Name;
                }
                tone = "accent"; title = diagCancelRequested ? "正在取消测试…" : "正在测试网络";
                sub = (cur.Length > 0 ? cur : "准备中") + " · 已完成 " + done + "/8";
                Ui.FillRound(g, new RectangleF(18, 77, W - 36, 5), 2.5f, Theme.Border);
                float progressWidth = (W - 36) * done / 8f;
                if (progressWidth > 0) Ui.FillRound(g, new RectangleF(18, 77, progressWidth, 5), 2.5f, Theme.Accent);
            }
            else if (diagState == "idle") { tone = "muted"; title = "尚未测试"; sub = "开始测试可查看连通性、认证状态和网络质量。"; }
            else if (diagState == "cancelled") { tone = "warn"; title = "测试已取消"; sub = "已完成项目保留。"; }
            else if (diagState == "error") { tone = "err"; title = "诊断未完成"; sub = lastDiagError == "未检测到可用校园网链路" ? lastDiagError : "请重新测试。"; }
            else { tone = lastDiagLevel <= 1 ? "ok" : (lastDiagLevel == 2 ? "warn" : "err"); title = lastDiagSummary; sub = ""; }
            if (mismatch && diagState != "idle")
            {
                tone = "warn";
                if (!diagRunning && diagState == "done") title = "网络已变化 · 历史结果";
                sub = string.IsNullOrEmpty(sub) ? "结果不代表当前网络" : sub + " · 网络环境已变化";
            }
            Color tc = Theme.TextOf(tone);
            using (SolidBrush fill = new SolidBrush(tc)) g.FillEllipse(fill, 18, 20, 10, 10);
            Ui.Txt(g, title, Ui.F(13F, FontStyle.Bold), Theme.Text, new Rectangle(38, 10, W - 56, 30), Ui.FL);
            if (!string.IsNullOrEmpty(sub))
                Ui.Txt(g, sub, Ui.F(Ui.PSmall), mismatch ? Theme.Warn : Theme.Text2, new Rectangle(18, 40, W - 36, 20), Ui.FL);
            if (!diagRunning && lastDiagAtUtc != DateTime.MinValue)
                Ui.Txt(g, "测试时间：" + FormatDiagTime(lastDiagAtUtc), Ui.F(Ui.PSmall), Theme.Muted, new Rectangle(18, 66, W - 36, 18), Ui.FL);

            // All eight results fit at the default window size. Details do not compete with data.
            int top = 108, rowH = 39;
            Ui.Card(g, new Rectangle(0, top, W, 350));
            Ui.Txt(g, "检测结果", Ui.F(Ui.PSection, FontStyle.Bold), Theme.Text, new Rectangle(18, top + 8, W - 36, 25), Ui.FL);
            for (int i = 0; i < 8; i++)
            {
                DiagRow d = i < rows.Count ? rows[i] : new DiagRow();
                DrawDiagRow(g, W, top + 33 + i * rowH, rowH, d, i >= 5);
            }
            if (!diagDetailsExpanded) { DrawDiagFooter(g, W, 466); return; }

            int envY = 470;
            Ui.Card(g, new Rectangle(0, envY, W, 140));
            Ui.Txt(g, "当前网络环境", Ui.F(Ui.PSection, FontStyle.Bold), Theme.Text, new Rectangle(18, envY + 10, W - 36, 24), Ui.FL);
            string[] envLabels = { "接入链路", "本机 IP", "认证门户", "网络接口", "默认网关", "WiFi SSID" };
            string[] envValues = { curEnvLink == "wired" ? "有线" : (curEnvLink == "wifi" ? "WiFi" : "—"), curEnvIp, curEnvPortal, curEnvAlias, curEnvGw, curEnvSsid };
            int col = (W - 36) / 3;
            for (int i = 0; i < 6; i++)
            {
                int x = 18 + (i % 3) * col, y = envY + 38 + (i / 3) * 35;
                Ui.Txt(g, envLabels[i], Ui.F(Ui.PTiny), Theme.Muted, new Rectangle(x, y, col - 10, 15), Ui.FL);
                Ui.Txt(g, string.IsNullOrEmpty(envValues[i]) ? "—" : envValues[i], Ui.F(Ui.PSmall, FontStyle.Bold), Theme.Text, new Rectangle(x, y + 15, col - 10, 18), Ui.FL);
            }
            if (lastDiagAtUtc != DateTime.MinValue)
                Ui.Txt(g, "测试时：" + diagEnvDesc, Ui.F(Ui.PTiny), mismatch ? Theme.Warn : Theme.Muted, new Rectangle(18, envY + 110, W - 36, 20), Ui.FL);
            DrawDiagFooter(g, W, 618);
        }

        private void DrawDiagFooter(Graphics g, int W, int y)
        {
            string result;
            if (diagRunning) result = "正在测试…";
            else if (diagState == "done" && lastDiagAtUtc != DateTime.MinValue) result = lastDiagSummary;
            else if (diagState == "cancelled") result = "测试已取消";
            else if (diagState == "error") result = "诊断未完成";
            else result = "尚未测试";
            string age = lastDiagAtUtc == DateTime.MinValue ? "尚未测试" : FormatAge(lastDiagAtUtc);
            string line = "测试结果：" + result + " · 上次测试：" + age;
            Ui.Txt(g, line, Ui.F(Ui.PSmall), Theme.Muted, new Rectangle(18, y, W - 36, 20), Ui.FL);
        }

        private void DrawDiagRow(Graphics g, int W, int y, int rowH, DiagRow d, bool quality)
        {
            bool running = diagRunning;
            int state = d == null ? 0 : d.State;
            string result = d == null ? "" : (d.Result ?? "");
            bool cancelledRow = result == "已取消";
            int level = d == null ? 0 : d.Level;

            // 左侧状态图标
            int ix = 18, iy = y + (rowH - 18) / 2;
            if (state == 1 && running && !cancelledRow)
            {
                float ang = (animTick * 36f) % 360f;
                using (Pen p = new Pen(Theme.Accent, 2f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(p, ix + 1, iy + 1, 16, 16, ang, 110);
                }
            }
            else
            {
                Color soft, tc;
                if (state == 2 && !cancelledRow && level == 1) { soft = Theme.OkSoft; tc = Theme.Ok; }
                else if (state == 2 && !cancelledRow && level == 2) { soft = Theme.WarnSoft; tc = Theme.Warn; }
                else if (state == 2 && !cancelledRow && level == 3) { soft = Theme.ErrSoft; tc = Theme.Err; }
                else { soft = Theme.Mix(Theme.Card, Theme.Border, 0.55); tc = Theme.Muted; }
                using (SolidBrush b = new SolidBrush(soft)) g.FillEllipse(b, ix, iy, 18, 18);
                if (state == 2 && !cancelledRow && level == 1)
                {
                    using (Pen p = new Pen(tc, 1.8f))
                    {
                        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                        g.DrawLines(p, new PointF[] { new PointF(ix + 4.5f, iy + 9.2f), new PointF(ix + 8f, iy + 12.6f), new PointF(ix + 13.6f, iy + 6.2f) });
                    }
                }
                else if (state == 2 && !cancelledRow && level == 3)
                {
                    using (Pen p = new Pen(tc, 1.8f))
                    {
                        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                        g.DrawLine(p, ix + 5.5f, iy + 5.5f, ix + 12.5f, iy + 12.5f);
                        g.DrawLine(p, ix + 12.5f, iy + 5.5f, ix + 5.5f, iy + 12.5f);
                    }
                }
                else if (state == 2 && !cancelledRow && level == 2)
                {
                    using (Pen p = new Pen(tc, 1.8f))
                    {
                        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                        g.DrawLine(p, ix + 9, iy + 4.5f, ix + 9, iy + 10f);
                        using (SolidBrush b = new SolidBrush(tc)) g.FillEllipse(b, ix + 8, iy + 12.2f, 2.2f, 2.2f);
                    }
                }
                else
                {
                    using (Pen p = new Pen(tc, 1.8f))
                    {
                        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                        g.DrawLine(p, ix + 5.5f, iy + 9, ix + 12.5f, iy + 9);
                    }
                }
            }

            string name = d == null ? "" : (d.Name ?? "");
            if (name == "下载速度" || name == "上传速度") name += "（估算）";
            int rw = Math.Min(280, W / 2);
            Ui.Txt(g, name, Ui.F(Ui.PBody, FontStyle.Regular), Theme.Text, new Rectangle(44, y + 3, W - 76 - rw, rowH - 6), Ui.FL);

            string stateTxt;
            Color sc;
            if (state == 1 && running && !cancelledRow)
            {
                int dots = (animTick / 4) % 4;
                stateTxt = "测试中" + new string('.', dots);
                sc = Theme.Accent;
            }
            else if (state == 0)
            {
                stateTxt = running ? "等待" : (diagState == "cancelled" ? "未执行" : "未测试");
                sc = Theme.Muted;
            }
            else
            {
                stateTxt = cancelledRow ? "已取消" : result;
                if (cancelledRow) sc = Theme.Muted;
                else if (level == 1) sc = Theme.Ok;
                else if (level == 2) sc = Theme.Warn;
                else if (level == 3) sc = Theme.Err;
                else sc = Theme.Muted;
            }
            Ui.Txt(g, stateTxt, Ui.F(quality ? Ui.PBody : Ui.PSmall, FontStyle.Bold), sc, new Rectangle(W - 18 - rw, y + 4, rw, rowH - 8), Ui.FR);

            using (Pen p = new Pen(Theme.Border, 1f))
                g.DrawLine(p, 18, y + rowH, W - 18, y + rowH);
        }

        private void SummarizeDiag(List<DiagRow> rows)
        {
            if (rows == null || rows.Count < 8) { lastDiagSummary = "外网不可达 · 请检查认证"; lastDiagLevel = 3; return; }
            bool extOk = rows[4].Level == 1 || rows[4].Level == 2;
            if (!extOk)
            {
                lastDiagSummary = "外网不可达 · 请检查认证";
                lastDiagLevel = 3;
                return;
            }
            bool connBad = false;
            for (int i = 0; i < 5; i++)
            {
                if (i == 4) continue;
                if (rows[i].Level >= 3) connBad = true;
            }
            bool qualityBad = false, qualityWarn = rows[4].Level == 2;
            for (int i = 5; i < 8; i++)
            {
                if (rows[i].Level >= 3) qualityBad = true;
                else if (rows[i].Level == 2) qualityWarn = true;
            }
            if (qualityBad)
            {
                lastDiagSummary = "外网可达，但网络质量较差";
                lastDiagLevel = 2;
            }
            else if (qualityWarn)
            {
                lastDiagSummary = rows[4].Level == 2 ? "外网可达 · HTTP 响应较慢" : "外网可达 · 部分质量指标异常";
                lastDiagLevel = 2;
            }
            else if (connBad)
            {
                lastDiagSummary = "外网可达 · 部分检测异常";
                lastDiagLevel = 2;
            }
            else
            {
                lastDiagSummary = "外网可达 · 网络正常";
                lastDiagLevel = 1;
            }
        }

        private void RunDiagnostics()
        {
            if (diagRunning) return;
            RefreshCurrentEnv();
            if (curEnvLink == "unknown")
            {
                diagState = "error";
                diagRows = new List<DiagRow>();
                lastDiagAtUtc = DateTime.MinValue;
                lastDiagError = "未检测到可用校园网链路";
                lastDiagSummary = lastDiagError;
                diagEnvKey = "";
                UpdateDiagButton(); InvalidateDiag(); return;
            }
            diagRunning = true;
            diagCancelRequested = false;
            diagState = "running";
            diagPct = 0;
            lastDiagSummary = "";
            lastDiagLevel = 1;
            lastDiagError = "";
            int runId = ++diagRunId;
            diagEnvKey = curEnvKey;
            diagEnvDesc = curEnvDesc;
            bool wired = curEnvLink == "wired";
            string alias = curEnvAlias;
            if (alias == "—") alias = "";
            diagRows = NetDiag.CreateRows(wired);
            List<DiagRow> rowsRef = diagRows;
            AppConfig diagConfig = cfg.Clone();
            UpdateDiagButton();
            EnsureAnimTimer();
            InvalidateDiag();
            Logger.Log("diag: start run=" + runId + "; env=" + diagEnvDesc);

            Thread t = new Thread(delegate()
            {
                NetDiag.Run(diagConfig, wired, alias, rowsRef,
                    delegate { Ui.Post(this, delegate { if (runId == diagRunId) InvalidateDiag(); }); },
                    delegate(int pct)
                    {
                        Ui.Post(this, delegate { if (runId == diagRunId) { diagPct = pct; InvalidateDiag(); } });
                    },
                    delegate { return runId == diagRunId && diagCancelRequested; },
                    delegate(string res)
                    {
                        Ui.Post(this, delegate
                        {
                            if (runId != diagRunId) return;
                            diagRunning = false;
                            diagCancelRequested = false;
                            lastDiagAtUtc = DateTime.UtcNow;
                            RefreshCurrentEnv();
                            if (res == "cancelled")
                            {
                                diagState = "cancelled";
                                lastDiagSummary = "测试已取消";
                                lastDiagLevel = 0;
                            }
                            else if (res != null && res.StartsWith("err:"))
                            {
                                diagState = "error";
                                lastDiagError = res.Substring(4);
                                lastDiagSummary = "诊断执行失败";
                                lastDiagLevel = 3;
                            }
                            else
                            {
                                diagState = "done";
                                SummarizeDiag(rowsRef);
                            }
                            diagPct = 100;
                            UpdateDiagButton();
                            InvalidateDiag();
                            Logger.Log("diag: finish run=" + runId + " state=" + diagState + " summary=" + lastDiagSummary);
                        });
                    });
            });
            t.IsBackground = true;
            t.Start();
        }

        private static string FormatAge(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "";
            double sec = (DateTime.UtcNow - utc).TotalSeconds;
            if (sec < 0) sec = 0;
            if (sec < 5) return "刚刚";
            if (sec < 60) return ((int)sec) + " 秒前";
            if (sec < 3600) return ((int)(sec / 60)) + " 分钟前";
            if (sec < 86400) return ((int)(sec / 3600)) + " 小时前";
            return ((int)(sec / 86400)) + " 天前";
        }

        private static string FormatDiagTime(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "尚未测试";
            DateTime t = utc.ToLocalTime();
            if (t.ToString("yyyy-MM-dd") == DateTime.Now.ToString("yyyy-MM-dd"))
                return "今天 " + t.ToString("HH:mm:ss");
            return t.ToString("MM-dd HH:mm:ss");
        }

        private bool ShouldAutoStartDiagOnEnter()
        {
            if (diagRunning) return false;
            if (diagRows == null || diagRows.Count < 8 || lastDiagAtUtc == DateTime.MinValue) return true;
            return (DateTime.UtcNow - lastDiagAtUtc).TotalSeconds >= AutoDiagMaxAgeSec;
        }

        private void TrackAutoDiagOnOnline()
        {
            try
            {
                AppStatus st = StatusStore.Peek();
                bool nowOnline = st != null && st.state == "online";
                bool recovered = hasAutoDiagOnline && !lastAutoDiagOnline && nowOnline;
                lastAutoDiagOnline = nowOnline;
                hasAutoDiagOnline = true;
                if (recovered)
                {
                    AutoRefreshPingIfNeeded();
                    if (!diagRunning) RunDiagnostics();
                }
            }
            catch { }
        }

        // ============================================================
        // 高级设置页
        // ============================================================
        private static readonly string[] AdvNames = new string[] {
            "在线巡检间隔（秒）", "探针超时（毫秒）", "WiFi 重连间隔（秒）", "每轮认证重试次数", "认证重试间隔（毫秒）", "夜间禁网重试间隔（秒）", "重连退避序列（秒）"
        };
        private static readonly string[] AdvHints = new string[] {
            "范围 10–3600，默认 60", "范围 1000–30000，默认 6000", "范围 5–600，默认 15", "范围 1–10，默认 3",
            "范围 500–60000，默认 4000", "范围 60–86400，默认 900", "1–10 个整数，每个 5–86400，默认 15,30,60,120,300"
        };

        private void LoadAdvFromCfg()
        {
            advDraft[0] = cfg.checkIntervalSec.ToString();
            advDraft[1] = cfg.probeTimeoutMs.ToString();
            advDraft[2] = cfg.wifiRetryIntervalSec.ToString();
            advDraft[3] = cfg.loginRetry.ToString();
            advDraft[4] = cfg.loginRetryDelayMs.ToString();
            advDraft[5] = cfg.nightRetryIntervalSec.ToString();
            advDraft[6] = string.Join(",", cfg.reconnectBackoffSec ?? new int[] { 15, 30, 60, 120, 300 });
            advTouched = false;
            advError = "";
        }

        private void EnsureAdvDraft()
        {
            if (!advTouched) LoadAdvFromCfg();
        }

        private bool AdvDirty()
        {
            if (!advTouched) return false;
            return (advDraft[0] ?? "").Trim() != cfg.checkIntervalSec.ToString()
                || (advDraft[1] ?? "").Trim() != cfg.probeTimeoutMs.ToString()
                || (advDraft[2] ?? "").Trim() != cfg.wifiRetryIntervalSec.ToString()
                || (advDraft[3] ?? "").Trim() != cfg.loginRetry.ToString()
                || (advDraft[4] ?? "").Trim() != cfg.loginRetryDelayMs.ToString()
                || (advDraft[5] ?? "").Trim() != cfg.nightRetryIntervalSec.ToString()
                || (advDraft[6] ?? "").Replace("，", ",").Replace(" ", "").Trim() != string.Join(",", cfg.reconnectBackoffSec ?? new int[] { 15, 30, 60, 120, 300 });
        }

        private void ResetAdvDraft()
        {
            advTouched = false;
            advError = "";
            LoadAdvFromCfg();
        }

        private bool ValidateAdvDraft(out string[] fieldErrors, out int[] ints, out int[] seq)
        {
            fieldErrors = new string[AdvCount];
            ints = new int[6];
            seq = new int[0];
            bool ok = true;
            int[][] ranges = new int[][] {
                new int[] { 10, 3600 }, new int[] { 1000, 30000 }, new int[] { 5, 600 },
                new int[] { 1, 10 }, new int[] { 500, 60000 }, new int[] { 60, 86400 }
            };
            for (int i = 0; i < 6; i++)
            {
                string raw = (advDraft[i] ?? "").Trim();
                int v;
                if (!int.TryParse(raw, out v))
                {
                    fieldErrors[i] = "需为整数";
                    ok = false;
                }
                else if (v < ranges[i][0] || v > ranges[i][1])
                {
                    fieldErrors[i] = "超出范围";
                    ok = false;
                }
                else ints[i] = v;
            }
            // 退避序列
            string sraw = (advDraft[6] ?? "").Replace("，", ",").Replace(" ", "").Trim();
            string[] parts = sraw.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            List<int> list = new List<int>();
            bool seqOk = parts.Length >= 1 && parts.Length <= 10;
            if (seqOk)
            {
                for (int k = 0; k < parts.Length; k++)
                {
                    int n;
                    if (!int.TryParse(parts[k], out n) || n < 5 || n > 86400) { seqOk = false; break; }
                    list.Add(n);
                }
            }
            if (!seqOk)
            {
                fieldErrors[6] = "需为 1–10 个 5–86400 的整数，逗号分隔";
                ok = false;
            }
            else seq = list.ToArray();
            return ok;
        }

        private void UpdateAdvUi()
        {
            string[] fieldErrors; int[] ints; int[] seq;
            bool valid = ValidateAdvDraft(out fieldErrors, out ints, out seq);
            string err = "";
            for (int i = 0; i < AdvCount; i++)
            {
                if (advInputs[i] != null && !advInputs[i].IsDisposed)
                {
                    advInputs[i].Invalid = fieldErrors[i] != null && fieldErrors[i].Length > 0;
                    advInputs[i].Invalidate();
                }
                if (err.Length == 0 && fieldErrors[i] != null && fieldErrors[i].Length > 0)
                    err = AdvNames[i] + "：" + fieldErrors[i];
            }
            advError = err;
            if (advErrLabel != null && !advErrLabel.IsDisposed)
            {
                advErrLabel.Text = err;
                advErrLabel.ForeColor = Theme.Err;
            }
            if (advSaveBtn != null && !advSaveBtn.IsDisposed)
                advSaveBtn.Enabled = AdvDirty() && valid;
        }

        private bool SaveAdvancedDraft()
        {
            string[] fieldErrors; int[] ints; int[] seq;
            if (!ValidateAdvDraft(out fieldErrors, out ints, out seq))
            {
                string err = "";
                for (int i = 0; i < AdvCount; i++)
                {
                    if (fieldErrors[i] != null && fieldErrors[i].Length > 0) { err = AdvNames[i] + "：" + fieldErrors[i]; break; }
                }
                advError = err.Length > 0 ? err : "参数校验失败";
                if (advErrLabel != null && !advErrLabel.IsDisposed) { advErrLabel.Text = advError; advErrLabel.ForeColor = Theme.Err; }
                return false;
            }
            AppConfig draft = cfg.Clone();
            draft.checkIntervalSec = ints[0];
            draft.probeTimeoutMs = ints[1];
            draft.wifiRetryIntervalSec = ints[2];
            draft.loginRetry = ints[3];
            draft.loginRetryDelayMs = ints[4];
            draft.nightRetryIntervalSec = ints[5];
            draft.reconnectBackoffSec = seq;
            draft.ApplyDefaults();
            string serr;
            if (!cfg.TryCommit(draft, out serr))
            {
                advError = "保存失败：" + serr;
                if (advErrLabel != null && !advErrLabel.IsDisposed) { advErrLabel.Text = advError; advErrLabel.ForeColor = Theme.Err; }
                return false;
            }
            daemon.Reload(cfg);
            advTouched = false;
            LoadAdvFromCfg();
            UpdateAdvUi();
            ToastAlways("高级参数已保存", "新的检测与重连参数已写入并生效");
            return true;
        }

        private void BuildAdvancedPage()
        {
            ClearPage();
            for (int i = 0; i < AdvCount; i++) advInputs[i] = null;
            advErrLabel = null;
            advSaveBtn = null;
            updCheckBtn = null;
            updStatusLabel = null;
            updAutoCheckToggle = null;
            updAutoInstallToggle = null;
            EnsureAdvDraft();
            int W = PageW();

            Lbl("高级设置", Ui.PTitle, FontStyle.Bold, Theme.Text, 0, 0, 300, 36, ContentAlignment.MiddleLeft, false);

            // 外观主题
            int ya = 48, ha = 66;
            MakeCard(0, ya, W, ha);
            CardLbl("外观主题", Ui.PSection, FontStyle.Bold, Theme.Text, 18, ya + 14, 260, 24, ContentAlignment.MiddleLeft, false);

            SegControl segTheme = new SegControl();
            segTheme.SetItems(new string[] { "浅色", "深色", "跟随系统" }, cfg.theme == "light" ? 0 : (cfg.theme == "dark" ? 1 : 2));
            Put(segTheme, W - 18 - segTheme.Width, ya + 15, segTheme.Width, 36, true);
            segTheme.SelectedChanged += delegate
            {
                string val = segTheme.SelectedIndex == 0 ? "light" : (segTheme.SelectedIndex == 1 ? "dark" : "system");
                string err;
                if (!WriteConfig(delegate(AppConfig d) { d.theme = val; }, out err))
                {
                    ToastAlways("保存失败", err);
                    return;
                }
                Theme.Set(ResolveThemeFromCfg(cfg));
                ApplyTitleBarTheme();
                RebuildAllForTheme();
            };

            // 连接检测参数
            int y1 = ya + ha + 12, h1 = 100;
            MakeCard(0, y1, W, h1);
            CardLbl("连接检测参数", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y1 + 14, 300, 24, ContentAlignment.MiddleLeft, false);
            int pad = 18, gap = 18;
            int colW = (W - pad * 2 - gap) / 2;
            AddParamField(0, pad, y1 + 37, colW);
            AddParamField(1, pad + colW + gap, y1 + 37, colW);

            // 自动重连参数
            int y2 = y1 + h1 + 12, h2 = 204;
            MakeCard(0, y2, W, h2);
            CardLbl("自动重连参数", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y2 + 14, 300, 24, ContentAlignment.MiddleLeft, false);
            AddParamField(2, pad, y2 + 38, colW);
            AddParamField(3, pad + colW + gap, y2 + 38, colW);
            AddParamField(4, pad, y2 + 90, colW);
            AddParamField(5, pad + colW + gap, y2 + 90, colW);
            // 退避序列（宽输入区）
            int ySeq = y2 + 146;
            int seqW = Math.Min(300, W / 2 - 20);
            CardLbl(AdvNames[6], Ui.PBody, FontStyle.Bold, Theme.Text, 18, ySeq, W - seqW - 46, 20, ContentAlignment.MiddleLeft, false);
            CardLbl("1–10 个整数，每个 5–86400 秒", Ui.PTiny, FontStyle.Regular, Theme.Muted, 18, ySeq + 20, W - seqW - 46, 28, ContentAlignment.TopLeft, true);
            advInputs[6] = new UiInput();
            advInputs[6].AllowSeparators = true;
            advInputs[6].Value = advDraft[6] ?? "";
            Put(advInputs[6], W - 18 - seqW, ySeq + 4, seqW, 38, true);
            HookAdvInput(6);

            // 运行维护
            int y4 = y2 + h2 + 12, h4 = 86;
            MakeCard(0, y4, W, h4);
            CardLbl("运行维护", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y4 + 14, 300, 24, ContentAlignment.MiddleLeft, false);
            FlatButton bLog = Btn("查看运行日志", BtnKind.Ghost, Ui.PSmall, delegate { OpenLog(); });
            Put(bLog, 18, y4 + 46, 118, 34, true);
            FlatButton bDir = Btn("打开配置目录", BtnKind.Ghost, Ui.PSmall, delegate
            {
                try
                {
                    Directory.CreateDirectory(Paths.AppDir);
                    Process.Start("explorer.exe", Paths.AppDir);
                }
                catch { }
            });
            Put(bDir, 146, y4 + 46, 128, 34, true);

            int yu = y4 + h4 + 12, hu = 208;
            MakeCard(0, yu, W, hu);
            CardLbl("版本更新", Ui.PSection, FontStyle.Bold, Theme.Text, 18, yu + 14, 240, 24, ContentAlignment.MiddleLeft, false);
            CardLbl("当前版本 v" + AppInfo.Version, Ui.PSmall, FontStyle.Regular, Theme.Text, 18, yu + 44, W - 170, 22, ContentAlignment.MiddleLeft, false);
            updCheckBtn = Btn("检查更新", BtnKind.Ghost, Ui.PSmall, delegate { CheckUpdate(true); });
            Put(updCheckBtn, W - 138, yu + 40, 120, 36, true);

            CardLbl("自动检查更新", Ui.PBody, FontStyle.Bold, Theme.Text, 18, yu + 82, W - 100, 20, ContentAlignment.MiddleLeft, false);
            CardLbl("启动时后台检查 GitHub 上最新正式版本（默认开启）。", Ui.PTiny, FontStyle.Regular, Theme.Muted, 18, yu + 102, W - 100, 20, ContentAlignment.MiddleLeft, false);
            updAutoCheckToggle = new ToggleSwitch();
            updAutoCheckToggle.Checked = cfg.autoCheckUpdates;
            Put(updAutoCheckToggle, W - 18 - 44, yu + 86, 44, 26, true);

            CardLbl("自动安装更新", Ui.PBody, FontStyle.Bold, Theme.Text, 18, yu + 128, W - 100, 20, ContentAlignment.MiddleLeft, false);
            CardLbl("发现新版本后自动下载、校验并静默安装（默认关闭）。", Ui.PTiny, FontStyle.Regular, Theme.Muted, 18, yu + 148, W - 100, 20, ContentAlignment.MiddleLeft, false);
            updAutoInstallToggle = new ToggleSwitch();
            updAutoInstallToggle.Checked = cfg.autoInstallUpdates;
            updAutoInstallToggle.Enabled = cfg.autoCheckUpdates;
            Put(updAutoInstallToggle, W - 18 - 44, yu + 132, 44, 26, true);

            updStatusLabel = CardLbl(updStatusText, Ui.PTiny, FontStyle.Regular, Theme.TextOf(updStatusTone), 18, yu + 174, W - 36, 26, ContentAlignment.TopLeft, true);
            updAutoCheckToggle.CheckedChanged += delegate
            {
                if (updToggleSync) return;
                bool on = updAutoCheckToggle.Checked;
                string err;
                if (!WriteConfig(delegate(AppConfig d) { d.autoCheckUpdates = on; if (!on) d.autoInstallUpdates = false; }, out err))
                {
                    SyncUpdateToggles();
                    ToastAlways("保存失败", err);
                    return;
                }
                SyncUpdateToggles();
                UpdateUpdateUi();
            };
            updAutoInstallToggle.CheckedChanged += delegate
            {
                if (updToggleSync) return;
                bool on = updAutoInstallToggle.Checked;
                string err;
                if (!WriteConfig(delegate(AppConfig d) { d.autoInstallUpdates = on; if (on) d.autoCheckUpdates = true; }, out err))
                {
                    SyncUpdateToggles();
                    ToastAlways("保存失败", err);
                    return;
                }
                SyncUpdateToggles();
                UpdateUpdateUi();
            };
            SyncUpdateToggles();
            UpdateUpdateUi();
            // 服务管理
            int y5 = yu + hu + 12, h5 = 120;
            MakeCard(0, y5, W, h5);
            CardLbl("服务管理", Ui.PSection, FontStyle.Bold, Theme.Text, 18, y5 + 14, 300, 24, ContentAlignment.MiddleLeft, false);
            string impact = "停止后台守护和自动重连。" + (cfg.autoStart ? "下次登录 Windows 仍会自启。" : "下次登录 Windows 不会自启。");
            CardLbl(impact, Ui.PSmall, FontStyle.Regular, Theme.Muted, 18, y5 + 42, W - 36, 38, ContentAlignment.TopLeft, true);
            FlatButton bQuit = Btn("退出并停止所有服务", BtnKind.DangerGhost, Ui.PSmall, delegate { ConfirmQuit(); });
            Put(bQuit, 18, y5 + 72, 156, 34, true);

            // Fixed non-scrolling action area: its parent is separate from the page scroll.
            if (advFooter == null) throw new InvalidOperationException("Missing advanced footer");
            Panel rule = new Panel();
            rule.BackColor = Theme.Border;
            rule.Bounds = new Rectangle(0, 0, W, 1);
            rule.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            advFooter.Controls.Add(rule);
            advErrLabel = new Label();
            advErrLabel.Font = Ui.F(Ui.PSmall);
            advErrLabel.ForeColor = Theme.Err;
            advErrLabel.TextAlign = ContentAlignment.MiddleLeft;
            advErrLabel.AutoEllipsis = true;
            advErrLabel.Bounds = new Rectangle(0, 8, W - 248, 42);
            advErrLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            advFooter.Controls.Add(advErrLabel);
            FlatButton bReset = Btn("恢复默认参数", BtnKind.Ghost, Ui.PSmall, delegate { ConfirmResetAdvanced(); });
            bReset.Bounds = new Rectangle(W - 228, 9, 112, 36);
            bReset.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            advFooter.Controls.Add(bReset);
            advSaveBtn = Btn("保存参数", BtnKind.Primary, Ui.PSmall, delegate { SaveAdvancedDraft(); });
            advSaveBtn.Bounds = new Rectangle(W - 106, 9, 106, 36);
            advSaveBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            advFooter.Controls.Add(advSaveBtn);

            SetPageHeight(y5 + h5 + 16);
            UpdateAdvUi();
        }

        private void AddParamField(int idx, int x, int y, int colW)
        {
            CardLbl(AdvNames[idx], Ui.PBody, FontStyle.Bold, Theme.Text, x, y, colW - 126, 20, ContentAlignment.MiddleLeft, false);
            CardLbl(AdvHints[idx], Ui.PTiny, FontStyle.Regular, Theme.Muted, x, y + 20, colW - 126, 32, ContentAlignment.TopLeft, true);
            UiInput ui = new UiInput();
            ui.DigitsOnly = true;
            ui.Value = advDraft[idx] ?? "";
            Put(ui, x + colW - 118, y + 2, 118, 38, true);
            advInputs[idx] = ui;
            HookAdvInput(idx);
        }

        private void HookAdvInput(int idx)
        {
            UiInput ui = advInputs[idx];
            if (ui == null) return;
            ui.Box.TextChanged += delegate
            {
                advDraft[idx] = ui.Value;
                advTouched = true;
                UpdateAdvUi();
                // 夜间禁网提示中的分钟换算不即时更新也可；保存/重建后展示最新提示
            };
        }

        private void ConfirmResetAdvanced()
        {
            string msg = "将把巡检间隔、探针超时、WiFi 重连、认证重试、退避序列与夜间重试间隔恢复为默认值。\n账号、密码、主题、通知与个人设置不会改变。";
            if (AdvDirty()) msg += "\n当前未保存的参数修改将被覆盖。";
            if (!AppDialog.Confirm(this, "恢复默认参数", msg, "恢复默认", false)) return;
            AppConfig draft = cfg.Clone();
            draft.ResetAdvancedDefaults();
            draft.ApplyDefaults();
            string err;
            if (!cfg.TryCommit(draft, out err))
            {
                advError = "保存失败：" + err;
                if (advErrLabel != null && !advErrLabel.IsDisposed) { advErrLabel.Text = advError; advErrLabel.ForeColor = Theme.Err; }
                ToastAlways("恢复默认失败", err);
                return;
            }
            daemon.Reload(cfg);
            advTouched = false;
            LoadAdvFromCfg();
            ToastAlways("已恢复默认参数", "账号、主题和通知设置未改动");
            DropCachedPage("advanced");
            if (nav == "advanced") SwitchPage(true, true);
        }

        // ============================================================
        // 工具方法
        // ============================================================
        private bool WriteConfig(Action<AppConfig> mutate, out string err)
        {
            err = "";
            AppConfig draft = cfg.Clone();
            mutate(draft);
            draft.ApplyDefaults();
            if (!cfg.TryCommit(draft, out err)) return false;
            daemon.Reload(cfg);
            return true;
        }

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
            return "最近检测：" + (sub.Length > 0 ? sub : "—");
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
        // 动画定时器
        // ============================================================
        private void EnsureAnimTimer()
        {
            if (animTimer == null)
            {
                animTimer = new System.Windows.Forms.Timer();
                animTimer.Interval = 90;
                animTimer.Tick += delegate
                {
                    animTick++;
                    bool any = false;
                    if (view == "login" && wBusy && loginStatus != null && !loginStatus.IsDisposed && loginStatus.Visible)
                    {
                        loginStatus.Tick = animTick;
                        loginStatus.Invalidate();
                        any = true;
                    }
                    if (pingBusy && pingCard != null && !pingCard.IsDisposed && pingCard.Visible)
                    {
                        pingCard.Invalidate();
                        any = true;
                    }
                    if (diagRunning && diagCanvas != null && !diagCanvas.IsDisposed && diagCanvas.Visible)
                    {
                        diagCanvas.Invalidate();
                        any = true;
                    }
                    if (!any)
                    {
                        try { animTimer.Stop(); } catch { }
                    }
                };
            }
            try { if (!animTimer.Enabled) animTimer.Start(); } catch { }
        }

        // ============================================================
        // 托盘 / 退出 / 关闭
        // ============================================================
        private void InitTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("打开主界面", null, delegate { ShowFromTray(); });
            menu.Items.Add("检测连接", null, delegate { daemon.RequestCheck(); });
            menu.Items.Add("尝试连接", null, delegate { daemon.RequestLogin(); });
            menu.Items.Add("查看运行日志", null, delegate { OpenLog(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出并停止所有服务", null, delegate { ConfirmQuit(); });
            tray = new NotifyIcon();
            tray.Icon = AppIcons.Main;
            tray.Text = "校园网自动登录";
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowFromTray(); };
            tray.Visible = true;
            UpdateTrayIcon();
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
                AppStatus st = StatusStore.Peek();
                string state = st == null ? "unknown" : st.state;
                tray.Icon = AppIcons.ForState(state);
                string txt = "校园网自动登录 · " + (state == "online" ? "在线" : (state == "busy" ? "连接中" : (state == "uncertain" || state == "unknown" ? "待验证" : (state == "stopped" ? "已暂停" : "离线"))));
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
            try { Notifier.Notify(title, body, "ui-" + Guid.NewGuid().ToString("N"), 0, true); } catch { }
        }

        private static string StatusSig(AppStatus st)
        {
            if (st == null) return "";
            return (st.state ?? "") + "|" + (st.detail ?? "") + "|" + (st.ip ?? "") + "|" + (st.link ?? "") + "|" + (st.daemonRunning ? "1" : "0");
        }

        private void OnDaemonStatusChanged()
        {
            if (!this.Visible)
            {
                Ui.Post(this, UpdateTrayIcon);
                Ui.Post(this, TrackAutoDiagOnOnline);
                return;
            }
            Ui.Post(this, SyncStatusFromDisk);
        }

        private void SyncStatusFromDisk()
        {
            try
            {
                AppStatus st = StatusStore.Peek();
                TrackAutoDiagOnOnline();
                UpdateSideStatus(st);
                string sig = StatusSig(st);
                if (sig == lastStatusSig)
                {
                    if (view == "main" && nav == "diag") RefreshCurrentEnv();
                    if (view == "main" && nav == "overview" && ovUpdated != null && !ovUpdated.IsDisposed && ovUpdated.Parent != null)
                    {
                        string txt = UpdatedText(st);
                        if (ovUpdated.Text != txt) ovUpdated.Text = txt;
                    }
                    if (view == "main" && nav == "diag" && !diagRunning && diagCanvas != null && !diagCanvas.IsDisposed && diagCanvas.Visible)
                    {
                        try { diagCanvas.Invalidate(); } catch { }
                    }
                    return;
                }
                lastStatusSig = sig;
                RefreshCurrentEnv();
                if (!string.IsNullOrEmpty(pingEnvKey) && pingEnvKey != curEnvKey) { hasPingResult = false; lastPingAtUtc = DateTime.MinValue; }
                UpdateTrayIcon();
                if (view != "main" || content == null || content.IsDisposed) return;
                if (nav == "overview")
                {
                    SwitchPage(true, true);
                }
                else
                {
                    DropCachedPage("overview");
                }
                if (nav == "diag")
                {
                    RefreshCurrentEnv();
                    InvalidateDiag();
                }
            }
            catch { }
        }

        private int updateBusy;
        private int launchedUpdaterPid;
        private FlatButton updCheckBtn;
        private Label updStatusLabel;
        private ToggleSwitch updAutoCheckToggle, updAutoInstallToggle;
        private string updStatusText = "尚未检查更新";
        private string updStatusTone = "muted";
        private bool updToggleSync = false;

        private void LogUpdate(string msg)
        {
            try { Logger.Log(msg); } catch { }
        }

        private bool PostUi(Action action)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return false;
                BeginInvoke(action);
                return true;
            }
            catch { return false; }
        }

        private void SyncUpdateToggles()
        {
            updToggleSync = true;
            try
            {
                if (updAutoCheckToggle != null && !updAutoCheckToggle.IsDisposed)
                {
                    updAutoCheckToggle.Checked = cfg.autoCheckUpdates;
                    updAutoCheckToggle.Invalidate();
                }
                if (updAutoInstallToggle != null && !updAutoInstallToggle.IsDisposed)
                {
                    updAutoInstallToggle.Checked = cfg.autoInstallUpdates;
                    updAutoInstallToggle.Enabled = cfg.autoCheckUpdates;
                    updAutoInstallToggle.Invalidate();
                }
            }
            finally { updToggleSync = false; }
        }

        private void UpdateUpdateUi()
        {
            if (updStatusLabel != null && !updStatusLabel.IsDisposed)
            {
                updStatusLabel.Text = updStatusText ?? "";
                updStatusLabel.ForeColor = Theme.TextOf(updStatusTone);
            }
            if (updCheckBtn != null && !updCheckBtn.IsDisposed)
            {
                bool busy = Thread.VolatileRead(ref updateBusy) != 0;
                updCheckBtn.Enabled = !busy;
                updCheckBtn.Text = busy ? "正在处理…" : "检查更新";
                updCheckBtn.Invalidate();
            }
        }

        private void SetUpdateStatus(string text, string tone)
        {
            updStatusText = text ?? "";
            updStatusTone = string.IsNullOrEmpty(tone) ? "muted" : tone;
            UpdateUpdateUi();
        }

        private void ResetUpdateBusy()
        {
            Interlocked.Exchange(ref updateBusy, 0);
            UpdateUpdateUi();
        }

        private void ShowUpdateOutcomeIfAny()
        {
            try
            {
                if (File.Exists(Paths.UpdateResultPath))
                {
                    string msg = File.ReadAllText(Paths.UpdateResultPath).Trim();
                    try { File.Delete(Paths.UpdateResultPath); } catch { }
                    if (msg.Length > 0) ToastAlways("更新未完成", msg);
                    updStatusText = msg.Length > 0 ? msg : "上次更新未完成。";
                    updStatusTone = "warn";
                }
                if (File.Exists(Paths.UpdateJournalPath))
                {
                    try { File.Delete(Paths.UpdateJournalPath); } catch { }
                    Logger.Log("update: found leftover journal from an interrupted update; continuing with current version");
                    if (updStatusText == "尚未检查更新")
                    {
                        updStatusText = "上次更新被中断，当前版本继续运行。";
                        updStatusTone = "warn";
                    }
                }
            }
            catch { }
        }

        private void CheckUpdate(bool manual)
        {
            if (Interlocked.Exchange(ref updateBusy, 1) != 0)
            {
                if (manual) ToastAlways("版本更新", "当前正在检查或下载更新，请稍候。");
                return;
            }
            SetUpdateStatus("正在检查更新…", "accent");
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateInfo info = null;
                UpdateException error = null;
                try { info = UpdateClient.Check(); }
                catch (UpdateException ex) { error = ex; }
                catch (Exception ex) { error = new UpdateException(UpdateErrorKind.Unknown, "检查更新失败。", ex); }
                if (!PostUi(delegate { HandleUpdateCheckResult(info, error, manual); })) ResetUpdateBusy();
            });
        }

        private void HandleUpdateCheckResult(UpdateInfo info, UpdateException error, bool manual)
        {
            if (closingForQuit || IsDisposed) { ResetUpdateBusy(); return; }
            if (error != null)
            {
                string msg = string.IsNullOrEmpty(error.Message) ? "检查更新失败。" : error.Message;
                SetUpdateStatus("更新检查失败：" + msg, "err");
                LogUpdate("update check failed: " + msg);
                ResetUpdateBusy();
                if (manual) ToastAlways("检查更新失败", msg);
                return;
            }
            if (info == null)
            {
                SetUpdateStatus("已是最新版本 v" + AppInfo.Version, "ok");
                ResetUpdateBusy();
                if (manual) ToastAlways("检查更新", "当前已是最新版本 v" + AppInfo.Version);
                return;
            }
            SetUpdateStatus("发现新版本 v" + info.Version, "warn");
            if (!manual && !cfg.autoInstallUpdates)
            {
                ResetUpdateBusy();
                ToastAlways("发现新版本", "v" + info.Version + " 已发布，可在「高级设置 → 版本更新」中安装。");
                return;
            }
            if (manual && !cfg.autoInstallUpdates)
            {
                bool yes = AppDialog.Confirm(this, "发现新版本",
                    "v" + info.Version + " 已发布（当前 v" + AppInfo.Version + "）。\n是否下载并安装？安装时程序会自动退出，完成后重新启动。",
                    "下载并安装", false);
                if (!yes)
                {
                    SetUpdateStatus("已取消更新", "muted");
                    ResetUpdateBusy();
                    return;
                }
            }
            SetUpdateStatus("正在下载 v" + info.Version + "… 0%", "accent");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string installer = null;
                UpdateException derr = null;
                int lastPct = -1;
                try
                {
                    installer = UpdateClient.Download(info.Version, delegate(int pct)
                    {
                        if (pct == lastPct) return;
                        lastPct = pct;
                        PostUi(delegate
                        {
                            if (updStatusText.StartsWith("正在下载", StringComparison.Ordinal))
                                SetUpdateStatus("正在下载 v" + info.Version + "… " + pct + "%", "accent");
                        });
                    });
                }
                catch (UpdateException ex) { derr = ex; }
                catch (Exception ex) { derr = new UpdateException(UpdateErrorKind.Unknown, "下载更新失败。", ex); }
                if (!PostUi(delegate { HandleUpdateDownloadResult(info, installer, derr); }))
                {
                    ResetUpdateBusy();
                    if (installer != null) UpdateClient.CleanupDirectory(Path.GetDirectoryName(installer));
                }
            });
        }

        private void HandleUpdateDownloadResult(UpdateInfo info, string installer, UpdateException error)
        {
            if (closingForQuit || IsDisposed)
            {
                ResetUpdateBusy();
                if (installer != null) UpdateClient.CleanupDirectory(Path.GetDirectoryName(installer));
                return;
            }
            if (error != null)
            {
                string msg = string.IsNullOrEmpty(error.Message) ? "下载或校验失败，请重试。" : error.Message;
                SetUpdateStatus("更新失败：" + msg, "err");
                LogUpdate("update download failed: " + error.Kind + ": " + msg);
                ResetUpdateBusy();
                ToastAlways("更新失败", msg);
                return;
            }
            if (!LaunchUpdater(info.Version, installer)) ResetUpdateBusy();
        }

        private bool LaunchUpdater(string version, string installer)
        {
            try
            {
                string appDir = Path.GetDirectoryName(Application.ExecutablePath);
                string updaterSrc = Path.Combine(appDir, "ZzuliUpdater.exe");
                if (!File.Exists(updaterSrc))
                {
                    string msg = "缺少更新程序 ZzuliUpdater.exe，请重新安装本软件。";
                    SetUpdateStatus("更新失败：" + msg, "err");
                    ToastAlways("更新失败", msg);
                    return false;
                }
                string updateDir = Path.GetDirectoryName(installer);
                string updaterCopy = Path.Combine(updateDir, "ZzuliUpdater.exe");
                if (!string.Equals(Path.GetFullPath(updaterSrc), Path.GetFullPath(updaterCopy), StringComparison.OrdinalIgnoreCase))
                    File.Copy(updaterSrc, updaterCopy, true);
                string args = "--installer \"" + installer + "\" --target-version " + version +
                    " --app-dir \"" + appDir + "\" --main-exe \"" + Application.ExecutablePath + "\" --wait-pid " + Process.GetCurrentProcess().Id +
                    " --log \"" + Paths.UpdateLogPath + "\" --lock \"" + Paths.UpdateLockPath + "\" --result \"" + Paths.UpdateResultPath +
                    "\" --journal \"" + Paths.UpdateJournalPath + "\"";
                ProcessStartInfo psi = new ProcessStartInfo(updaterCopy, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = updateDir;
                Process updater = Process.Start(psi);
                if (updater == null) throw new Exception("无法启动更新程序。");
                UpdateLock.Write(Paths.UpdateLockPath, updater.Id);
                Interlocked.Exchange(ref launchedUpdaterPid, updater.Id);
                Logger.Log("update: launched updater pid=" + updater.Id + " target=v" + version);
                SetUpdateStatus("正在退出并安装 v" + version + "…", "accent");
                ExitForUpdate();
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log("update launch failed: " + ex.GetType().Name + ": " + ex.Message);
                string msg = "无法启动更新程序：" + ex.Message;
                SetUpdateStatus("更新失败：" + msg, "err");
                ToastAlways("更新失败", msg);
                return false;
            }
        }

        private void ExitForUpdate()
        {
            if (closingForQuit) return;
            closingForQuit = true;
            Logger.Log("ui: exiting for update/install");
            try { if (installerSignalTimer != null) installerSignalTimer.Stop(); } catch { }
            try { if (uiSyncTimer != null) uiSyncTimer.Stop(); } catch { }
            try { if (trimTimer != null) trimTimer.Stop(); } catch { }
            try { if (animTimer != null) animTimer.Stop(); } catch { }
            try { daemon.Shutdown(); } catch { }
            try { Notifier.ClearTray(tray); if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } } catch { }
            try { Application.Exit(); } catch { }
        }

        private void WriteQuitMarker()
        {
            try
            {
                Directory.CreateDirectory(Paths.AppDir);
                File.WriteAllText(Paths.QuitMarkerPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            }
            catch { }
        }

        private void ConfirmQuit()
        {
            string msg = "将立即停止后台守护与自动重连，并移除看门狗任务。\n开机自启" + (cfg.autoStart ? "仍开启：下次登录 Windows 会再次启动本软件。" : "已关闭：下次登录 Windows 不会自动启动。") + "\n确定退出吗？";
            if (!AppDialog.Confirm(this, "退出并停止所有服务", msg, "退出并停止服务", true)) return;
            Quit();
        }

        private void Quit()
        {
            if (closingForQuit) return;
            closingForQuit = true;
            Logger.Log("ui: quit requested, stopping services");
            WriteQuitMarker();
            try { if (installerSignalTimer != null) installerSignalTimer.Stop(); } catch { }
            try { if (uiSyncTimer != null) uiSyncTimer.Stop(); } catch { }
            try { if (trimTimer != null) trimTimer.Stop(); } catch { }
            try { if (animTimer != null) animTimer.Stop(); } catch { }
            try { AutoStart.RemoveWatchdogTask(); } catch { }
            try { daemon.Shutdown(); } catch { }
            try { Notifier.ClearTray(tray); if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } } catch { }
            try { Application.Exit(); } catch { }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (closingForQuit) return;
            if (e.CloseReason == CloseReason.UserClosing)
            {
                if (cfg.HasAccount() && cfg.keepAlive)
                {
                    e.Cancel = true;
                    this.Hide();
                    return;
                }
                Logger.Log("ui: window closed, stop services (keepAlive=" + cfg.keepAlive + ")");
                WriteQuitMarker();
                try { AutoStart.RemoveWatchdogTask(); } catch { }
                try { daemon.Shutdown(); } catch { }
                try { if (installerSignalTimer != null) installerSignalTimer.Stop(); } catch { }
                try { if (uiSyncTimer != null) uiSyncTimer.Stop(); } catch { }
                try { if (trimTimer != null) trimTimer.Stop(); } catch { }
                try { if (animTimer != null) animTimer.Stop(); } catch { }
            }
            else if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                try { daemon.Shutdown(); } catch { }
            }
        }

        private void MainForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            try { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
            try { if (installerSignalTimer != null) { installerSignalTimer.Stop(); installerSignalTimer.Dispose(); } } catch { }
            try { if (uiSyncTimer != null) { uiSyncTimer.Stop(); uiSyncTimer.Dispose(); } } catch { }
            try { if (trimTimer != null) { trimTimer.Stop(); trimTimer.Dispose(); } } catch { }
            try { if (animTimer != null) { animTimer.Stop(); animTimer.Dispose(); } } catch { }
            try { Notifier.ClearTray(tray); if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } } catch { }
        }
    }
}

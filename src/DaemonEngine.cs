using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    public class DaemonEngine
    {
        private volatile AppConfig cfg;
        private readonly AppConfig sharedConfig;
        private readonly object operationLock = new object();
        [ThreadStatic] private static int activeWorkerGen;
        private FileSystemWatcher cfgWatcher;
        private int cfgReloadPending = 0;
        private Thread worker;
        // netsh writes in the system ANSI code page (GBK on zh-CN Windows); decode with 936
        // explicitly so Chinese error hints are not mojibake in the log.
        private static readonly System.Text.Encoding Gbk = System.Text.Encoding.GetEncoding(936);
        private volatile bool running = false;
        private volatile bool shuttingDown = false;
        private volatile int workerGen = 0;       // bumped on every Start/Stop so an old worker can never keep looping
        // Serializes Start()/Stop(): the UI thread (keep-alive toggle) and the config-reload
        // thread could otherwise race and leave an old worker alive together with a new one.
        private readonly object lifeLock = new object();
        private readonly object statusLock = new object();
        private string lastLinkLogKey = "";       // avoid repeating the same "using portal / link" lines every cycle
        private string lastDualNoteKey = "";
        private DateTime lastSsidOkUtc = DateTime.MinValue;
        private bool lastOnline = false;
        private bool hasLastOnline = false;
        private int offlineStreak = 0;
        private AppStatus status = new AppStatus();

        // 0 none, 1 probe only, 2 ensure connection. Last explicit pending request wins.
        private int pendingAction = 0;
        private int standaloneBusy = 0;
        private volatile bool wakeRequested = false;
        private readonly object wakeLock = new object();
        private volatile bool nightBlocked = false;          // portal said "本时段禁止上网" (campus network closed for the night)
        private readonly long myPid = Process.GetCurrentProcess().Id;
        private string lastNotifyKind = "";         // edge-triggered toast: only notify when the state actually changes
        private DateTime offlineSinceUtc = DateTime.MinValue; // start of the current offline episode
        private bool offlineFromOnline = false;      // episode started while we were online
        private bool offlineNotified = false;        // this episode has already produced a toast
        private string curLink = "";                // current link kind: "wired" | "wifi" | ""
        private DateTime lastNetWakeUtc = DateTime.MinValue;
        private DateTime lastWifiHintUtc = DateTime.MinValue;
        // Wired session tracking: the AC keeps a wired session alive for a while after the
        // cable/NIC drops, and WiFi logins for the same account are then rejected with 512.
        private DateTime lastWiredOnlineUtc = DateTime.MinValue;
        private string lastWiredIp = "";
        private string lastWiredName = "";
        private string lastWiredMac = "";
        private bool staleSession = false;          // last login was rejected with 512 (account still online elsewhere)
        private DateTime staleSinceUtc = DateTime.MinValue;       // when 512 was first seen (for the probe cadence)
        private DateTime lastStaleLogoutUtc = DateTime.MinValue; // rate-limit for clearing a stale session
        private const int WiredGraceMs = 12000;     // wait this long for a flickering wired link before using WiFi
        private const int StaleRetrySec = 15;       // probe interval right after a 512 (ramps up to 60s while it lasts)
        private const int StaleLogoutEverySec = 60; // try to clear a stale session at most this often

        public event Action StatusChanged;

        public DaemonEngine(AppConfig config)
        {
            sharedConfig = config;
            cfg = config.Clone();
            try { Directory.CreateDirectory(Paths.AppDir); StartConfigWatch(); } catch { }
            // Resume from sleep/hibernate: reconnect right away instead of waiting out the
            // current sleep interval (which may be several minutes / the night retry window).
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            }
            catch { }
            // Cable unplugged / plugged back, WiFi disconnected / reconnected, DHCP renewed:
            // wake the worker immediately so the switch (wired <-> wireless) happens in ~1s
            // instead of waiting for the next polling cycle.
            try
            {
                System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += delegate { OnNetworkChanged("address changed"); };
                System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged +=
                    delegate(object s, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e) { OnNetworkChanged("availability=" + e.IsAvailable); };
            }
            catch { }
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
            offlineStreak = 0;
            nightBlocked = false;
            Logger.Log("system resumed from sleep, re-check now");
            Wake();
        }

        private void OnNetworkChanged(string what)
        {
            try
            {
                if (nightBlocked) return; // during the nightly ban extra attempts are pointless
                if ((DateTime.UtcNow - lastNetWakeUtc).TotalSeconds < 5) return; // debounce bursts of events
                lastNetWakeUtc = DateTime.UtcNow;
                Logger.Log("network change (" + what + "), re-check now");
                Wake();
            }
            catch { }
        }

        private void Wake()
        {
            wakeRequested = true;
            lock (wakeLock) { Monitor.Pulse(wakeLock); }
        }

        public void Reload(AppConfig config)
        {
            AppConfig next = config.Clone();
            string before = NetConfigSig(cfg);
            cfg = next;
            if (before != NetConfigSig(next)) Wake();
        }

        // Hot-reload: config.json may be edited on disk while the app is running (e.g. by a
        // test/automation script). Pick up the new settings without restarting the process,
        // so the daemon's uptime, timers and session state stay intact.
        private void StartConfigWatch()
        {
            if (cfgWatcher != null) return; // one watcher for the lifetime of the engine (no handle leak on restart)
            try
            {
                string path = Paths.ConfigPath;
                string dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                cfgWatcher = new FileSystemWatcher(dir, Path.GetFileName(path));
                cfgWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime;
                cfgWatcher.Changed += delegate { ScheduleConfigReload(); };
                cfgWatcher.Created += delegate { ScheduleConfigReload(); };
                cfgWatcher.Renamed += delegate { ScheduleConfigReload(); };
                cfgWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Logger.Log("config watch init failed: " + ex.Message); }
        }

        private void ScheduleConfigReload()
        {
            if (shuttingDown || Interlocked.Exchange(ref cfgReloadPending, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Thread.Sleep(150);
                    for (int i = 0; i < 10; i++)
                    {
                        AppConfig fresh, old = null;
                        string before = "";
                        lock (AppConfig.SyncRoot)
                        {
                            fresh = TryLoadConfigStrict();
                            if (shuttingDown) return;
                            if (fresh != null)
                            {
                                old = cfg;
                                before = NetConfigSig(old);
                                sharedConfig.CopyFrom(fresh);
                                cfg = fresh.Clone();
                                Logger.SetSecrets(fresh.username, fresh.password);
                            }
                        }
                        if (fresh != null)
                        {
                            bool wantRunning = fresh.keepAlive && fresh.HasAccount();
                            if (!wantRunning && running) Stop();
                            else if (wantRunning && !running) Start();
                            if (old.autoStart != fresh.autoStart || old.keepAlive != fresh.keepAlive)
                            {
                                AutoStart.QueueApply(null);
                            }
                            if (before != NetConfigSig(fresh))
                            {
                                nightBlocked = false;
                                offlineStreak = 0;
                                Wake();
                            }
                            Logger.Log("configuration reloaded");
                            break;
                        }
                        Thread.Sleep(150);
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref cfgReloadPending, 0); }
            });
        }

        private static string NetConfigSig(AppConfig c)
        {
            if (c == null) return "";
            return (c.username ?? "") + "|" + (c.password ?? "") + "|" + (c.accountSuffix ?? "") + "|" + (c.netMode ?? "") + "|" + c.keepAlive
                + "|" + c.checkIntervalSec + "|" + c.wifiRetryIntervalSec + "|" + c.probeTimeoutMs + "|" + c.loginRetry + "|" + c.loginRetryDelayMs
                + "|" + c.nightRetryIntervalSec + "|" + c.reconnectBackoffSec.Length + "|" + string.Join(",", Array.ConvertAll(c.reconnectBackoffSec, delegate(int x) { return x.ToString(); }))
                + "|" + (c.probeUrls == null ? "" : string.Join(",", c.probeUrls.ToArray()))
                + "|" + c.portal + "|" + c.portalApi + "|" + c.portalWired + "|" + c.portalWiredApi + "|" + c.ssid;
        }

        // Strict load: never fall back to defaults on a half-written file (AppConfig.Load does).
        private static AppConfig TryLoadConfigStrict()
        {
            return AppConfig.LoadStrict();
        }

        // Never let a manual operation and a daemon cycle authenticate at the same time.
        public void RequestLogin() { RequestOperation(2); }
        public void RequestCheck() { RequestOperation(1); }

        private void RequestOperation(int action)
        {
            if (shuttingDown) return;
            if (running)
            {
                Interlocked.Exchange(ref pendingAction, action);
                Wake();
                return;
            }
            if (Interlocked.Exchange(ref standaloneBusy, 1) == 1) return;
            Thread t = new Thread(delegate()
            {
                try
                {
                    lock (operationLock)
                    {
                        if (shuttingDown) return;
                        if (running)
                        {
                            Interlocked.Exchange(ref pendingAction, action);
                            Wake();
                            return;
                        }
                        if (action == 2) StandaloneLogin(); else StandaloneCheck();
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log("manual operation failed: " + ex.GetType().Name);
                    SetStatus("unknown", "检测或连接未完成，请重试", "");
                }
                finally { Interlocked.Exchange(ref standaloneBusy, 0); }
            });
            t.IsBackground = true;
            t.Name = "ZzuliManualOperation";
            t.Start();
        }

        private bool PickStandaloneAdapter(out NetAdapter adapter, out string ip, out string mac, out PortalSite site, out bool wired)
        {
            adapter = NetUtil.PickAdapter(cfg.netMode);
            ip = ""; mac = ""; site = null; wired = false;
            if (adapter == null) return false;
            if (!adapter.IsWireless && string.IsNullOrEmpty(adapter.IPv4))
            {
                NetAdapter wiredReady = null;
                foreach (NetAdapter a in NetUtil.ListAdapters())
                {
                    if (!a.IsWireless && a.Up && !string.IsNullOrEmpty(a.IPv4)) { wiredReady = a; break; }
                }
                if (wiredReady != null) adapter = wiredReady;
            }
            ip = adapter.IPv4 ?? "";
            mac = GetMac(adapter.Name);
            wired = !adapter.IsWireless;
            site = PortalClient.SiteFor(cfg, wired);
            return true;
        }

        private void StandaloneCheck()
        {
            SetStatus("busy", "正在检测连接…", "");
            NetAdapter adapter; string ip, mac; PortalSite site; bool wired;
            if (!PickStandaloneAdapter(out adapter, out ip, out mac, out site, out wired))
            {
                curLink = "";
                SetStatus("offline", "未检测到可用网卡", "");
                return;
            }
            curLink = wired ? "wired" : "wifi";
            if (string.IsNullOrEmpty(ip))
            {
                SetStatus("offline", wired ? "有线未连接或尚未获取到 IP" : "WiFi 未连接（" + cfg.ssid + "）", "");
                return;
            }
            Logger.Log("manual connectivity check: link=" + curLink + " ip=" + ip + " mode=" + cfg.netMode);
            bool hijacked = false;
            bool sessionOnline = false;
            try { sessionOnline = PortalClient.IsSessionOnline(cfg, site); } catch { }
            bool reachable = false;
            try { reachable = PortalClient.HasInternet(cfg, out hijacked); } catch { }
            if (reachable)
                SetStatus("online", "外网可达", ip);
            else if (sessionOnline && !hijacked)
                SetStatus("uncertain", "门户会话在线，外网尚未验证", ip);
            else
                SetStatus("offline", hijacked ? "门户要求认证" : "外网不可达，原因待确认", ip);
        }

        private void StandaloneLogin()
        {
            SetStatus("busy", "正在尝试连接…", "");
            NetAdapter adapter; string ip, mac; PortalSite site; bool wired;
            if (!PickStandaloneAdapter(out adapter, out ip, out mac, out site, out wired))
            {
                curLink = "";
                SetStatus("offline", "未检测到可用网卡", "");
                return;
            }
            curLink = wired ? "wired" : "wifi";
            if (!wired && !EnsureWireless(adapter, ref ip, ref mac))
            {
                SetStatus("offline", "WiFi 尚未连接到 " + cfg.ssid, "");
                return;
            }
            if (string.IsNullOrEmpty(ip))
            {
                SetStatus("offline", wired ? "有线未连接或尚未获取到 IP" : "WiFi 未连接（" + cfg.ssid + "）", "");
                return;
            }
            bool hijacked = false;
            if (PortalClient.HasInternet(cfg, out hijacked))
            {
                SetStatus("online", "外网可达，无需重复认证", ip);
                return;
            }
            if (!hijacked && PortalClient.IsSessionOnline(cfg, site))
            {
                SetStatus("uncertain", "门户会话在线，外网尚未验证", ip);
                return;
            }
            if (!Alive(0)) return;
            Logger.Log("manual auth once: link=" + curLink + " ip=" + ip + " mode=" + cfg.netMode);
            LoginWithRetry(site, ip, mac, wired, 0);
        }

        public bool IsRunning { get { return running; } }

        public void Start()
        {
            lock (lifeLock)
            {
                if (running || shuttingDown) return;
                running = true;
                int myGen = ++workerGen;
                StartConfigWatch();
                Thread old = worker;
                if (old == null || !old.IsAlive)
                {
                    SpawnWorkerLocked(myGen);
                    return;
                }
                // An old worker may still be winding down (blocked in an HTTP probe). Do not
                // start a second one next to it: wait for it to exit, then spawn under the lock.
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { old.Join(); } catch { }
                    lock (lifeLock)
                    {
                        if (!running || workerGen != myGen) return;       // stopped/toggled again meanwhile
                        if (worker != null && worker.IsAlive) return;
                        SpawnWorkerLocked(myGen);
                    }
                });
            }
        }

        private void SpawnWorkerLocked(int myGen)
        {
            worker = new Thread(delegate() { WorkerLoop(myGen); }) { IsBackground = true, Name = "ZzuliDaemon" };
            worker.Start();
        }

        // 停止自动保持连接：工作线程退出，保留最近一次真实联网状态，仅将 daemonRunning 置为 false；
        // 若此前处于检测中/未知状态则归为离线并说明暂停。
        public void Stop()
        {
            lock (lifeLock)
            {
                bool wasRunning = running || worker != null || status.daemonRunning;
                running = false;
                workerGen++;
                lock (wakeLock) { Monitor.Pulse(wakeLock); }
                // Do not wait on the UI thread or discard a live worker reference.
                // Start() waits for the old generation to exit before spawning a new one.
                Interlocked.Exchange(ref pendingAction, 0);
                bool changed = false;
                lock (statusLock)
                {
                    if (status.daemonRunning) changed = true;
                    status.daemonRunning = false;
                    if (status.state == "busy" || status.state == "unknown" || status.state == "stopped" || string.IsNullOrEmpty(status.state))
                    {
                        status.state = "unknown";
                        status.detail = "自动保持连接已暂停，联网状态待检测";
                        changed = true;
                    }
                    status.updatedAt = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
                    status.heartbeat = Heartbeat.NowEpoch();
                    status.pid = myPid;
                    if (string.IsNullOrEmpty(status.startedAt)) status.startedAt = LoggerStatusStart();
                    StatusStore.Publish(status);
                }
                if (wasRunning) Logger.Log("daemon stopped: auto keep-alive paused");
                if (changed && StatusChanged != null) { try { StatusChanged(); } catch { } }
            }
        }

        public void Shutdown()
        {
            shuttingDown = true;
            try { if (cfgWatcher != null) { cfgWatcher.Dispose(); cfgWatcher = null; } } catch { }
            Stop();
        }

        private bool Alive(int gen)
        {
            if (gen == 0) return !shuttingDown; // 一次性手动认证任务
            return running && gen == workerGen;
        }

        private void SetStatus(string state, string detail, string ip)
        {
            bool changed;
            int fire;
            lock (statusLock)
            {
                if (shuttingDown || (activeWorkerGen != 0 && !Alive(activeWorkerGen))) return;
                string newIp = ip ?? "";
                string newDetail = Logger.Redact(detail ?? "");
                string newLink = curLink ?? "";
                bool prevRunning = status.daemonRunning;
                changed = prevRunning != running
                    || !string.Equals(status.state, state, StringComparison.Ordinal)
                    || !string.Equals(status.detail, newDetail, StringComparison.Ordinal)
                    || !string.Equals(status.ip, newIp, StringComparison.Ordinal)
                    || !string.Equals(status.link, newLink, StringComparison.Ordinal);
                status.state = state;
                status.detail = newDetail;
                status.ip = newIp;
                status.link = newLink;
                status.daemonRunning = running;
                status.updatedAt = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
                status.heartbeat = Heartbeat.NowEpoch();
                status.pid = myPid;
                if (string.IsNullOrEmpty(status.startedAt)) status.startedAt = LoggerStatusStart();
                StatusStore.Publish(status);
            }
            fire = changed ? 1 : 0;
            // Edge-triggered for the UI: only notify on an actual state change (the overview page
            // updates its "最近检测" time through its own timer while visible).
            if (fire == 1 && StatusChanged != null) StatusChanged();
        }

        private static string LoggerStatusStart()
        {
            try { return Process.GetCurrentProcess().StartTime.ToString("yyyy/MM/dd HH:mm:ss"); }
            catch { return DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss"); }
        }

        private void WorkerLoop(int myGen)
        {
            activeWorkerGen = myGen;
            if (!Alive(myGen)) return;
            Logger.Log("===== daemon started (mode=" + cfg.netMode + ", pid=" + myPid + ", gen=" + myGen + ") =====");
            SetStatus("busy", "守护进程已启动", "");
            Heartbeat.Beat(true);
            while (running && myGen == workerGen)
            {
                try { lock (operationLock) { if (Alive(myGen)) Cycle(myGen); } }
                catch (Exception ex) { Logger.Log("cycle exception: " + ex.GetType().Name); }

                if (!running || myGen != workerGen) break;
                // Wait for the next round. Wrapped so an exception here can never silently
                // kill the worker thread (which would leave a live process with no login loop).
                try
                {
                    int waitSec;
                    if (nightBlocked) waitSec = cfg.nightRetryIntervalSec;
                    else if (!adapterReady) waitSec = cfg.wifiRetryIntervalSec;
                    else if (staleSession) waitSec = StaleWaitSec();
                    else if (offlineStreak > 0) waitSec = Backoff();
                    else waitSec = cfg.checkIntervalSec;
                    if (waitSec < 3) waitSec = 3;
                    Sleep(myGen, waitSec * 1000);
                }
                catch (Exception ex)
                {
                    Logger.Log("worker wait exception: " + ex.Message);
                    Thread.Sleep(5000);
                }
            }
            Logger.Log("===== daemon stopped (gen=" + myGen + ") =====");
        }

        private bool adapterReady = false;

        private int Backoff()
        {
            int idx = Math.Max(0, Math.Min(offlineStreak - 1, cfg.reconnectBackoffSec.Length - 1));
            return cfg.reconnectBackoffSec[idx];
        }

        private void Sleep(int myGen, int ms)
        {
            int left = ms;
            while (running && myGen == workerGen && left > 0)
            {
                lock (wakeLock)
                {
                    if (wakeRequested)
                    {
                        // a wake signal arrived while we were busy (pulse lost): consume it now
                        wakeRequested = false;
                        break;
                    }
                    int step = Math.Min(500, left);
                    if (Monitor.Wait(wakeLock, step))
                    {
                        wakeRequested = false;
                        break; // woken early (manual request / stop / resume / network change)
                    }
                    left -= step;
                }
                // Keep status.json's heartbeat fresh during long waits. Done outside wakeLock so
                // the file write never blocks Wake()/Stop() on other threads.
                if (Alive(myGen)) Heartbeat.Beat(false);
            }
        }

        // Edge-triggered notifications: toast only when the reported state actually changes.
        // While the same state repeats (e.g. still failing every backoff cycle) stay silent.
        private void NotifyEdge(string kind, string title, string body)
        {
            if (shuttingDown || (activeWorkerGen != 0 && !Alive(activeWorkerGen))) return;
            if (kind == lastNotifyKind) return;
            lastNotifyKind = kind;
            if (!cfg.notifyEnabled) return;
            if (!cfg.NotifyKindEnabled(kind)) return;
            if (cfg.notifySound)
            {
                try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
            }
            Notifier.Notify(title, body, kind, cfg.notifyCooldownSec, true);
        }

        private string NightRetryLabel()
        {
            int s = cfg.nightRetryIntervalSec <= 0 ? 900 : cfg.nightRetryIntervalSec;
            return (s >= 60 && s % 60 == 0) ? (s / 60) + " 分钟" : s + " 秒";
        }

        private void Cycle(int myGen)
        {
            int pending = Interlocked.Exchange(ref pendingAction, 0);
            bool forcedLogin = pending == 2;
            if (!Alive(myGen)) return;
            if (pending == 1) { StandaloneCheck(); return; }
            if (forcedLogin)
            {
                offlineStreak = 0;
                nightBlocked = false;
                lastStaleLogoutUtc = DateTime.MinValue;
            }
            if (!cfg.HasAccount())
            {
                adapterReady = false;
                SetStatus("offline", "未填写账号密码，仅检测网络", "");
                Logger.Log("account not configured, skip auth");
                return;
            }

            NetAdapter adapter = NetUtil.PickAdapter(cfg.netMode);
            if (adapter == null)
            {
                adapterReady = false;
                SetStatus("offline", "未检测到可用网卡", "");
                Logger.Log("no matching adapter for mode=" + cfg.netMode);
                return;
            }

            // Auto mode: a wired NIC can drop for a few seconds (USB NIC reset, DHCP renew, loose
            // cable) while the AC still holds our wired session. Falling back to WiFi right away
            // is pointless then -- the WiFi portal rejects the same account with 512 ("already
            // online"). Wait a short grace period for wired to come back before using WiFi.
            if (cfg.netMode == "auto" && adapter.IsWireless)
            {
                NetAdapter wiredBack = WaitWiredGrace(adapter, myGen);
                if (!Alive(myGen)) return; // stopped / restarted while waiting for the wired link
                if (wiredBack != null) adapter = wiredBack;
            }

            string ip = adapter.IPv4;
            string mac = GetMac(adapter.Name);
            curLink = adapter.IsWireless ? "wifi" : "wired";
            if (!adapter.IsWireless)
            {
                lastWiredIp = ip;
                lastWiredName = adapter.Name;
                lastWiredMac = mac;
            }

            // Wireless: try to connect to saved profile when not on target SSID
            if (adapter.IsWireless)
            {
                if (!EnsureWireless(adapter, ref ip, ref mac))
                {
                    adapterReady = false;
                    SetStatus("busy", "正在连接 WiFi：" + cfg.ssid, ip);
                    return;
                }
                if (!Alive(myGen)) return;
            }
            else
            {
                if (string.IsNullOrEmpty(ip))
                {
                    adapterReady = false;
                    SetStatus("busy", "等待有线网络获取 IP", "");
                    return;
                }
            }

            adapterReady = true;

            // Choose the portal site by link type: wired -> 10.30.1.19, wireless -> 10.168.6.10.
            PortalSite site = PortalClient.SiteFor(cfg, !adapter.IsWireless);
            bool wired = !adapter.IsWireless;
            string linkLabel = wired ? "有线" : "WiFi";
            // Repeat the link/portal lines only when something actually changed (keeps the log
            // readable and slows down the 200 KB rolling truncation, so overnight history lasts).
            string linkKey = (wired ? "wired" : "wifi") + "|" + adapter.Name + "|" + ip + "|" + site.Portal + "|" + cfg.netMode;
            if (linkKey != lastLinkLogKey)
            {
                lastLinkLogKey = linkKey;
                Logger.Log("using portal " + site.Portal + (wired ? " (wired)" : " (wireless)"));
                Logger.Log("link: " + linkLabel + " [" + adapter.Name + "] ip=" + ip + " mode=" + cfg.netMode);
            }
            LogDualLinkNote(wired, adapter);

            // Real internet wins over the portal's session flag: chkstatus result=1 can be
            // reported while traffic is still hijacked (e.g. wireless logged in with the
            // wrong operator suffix), which previously showed "在线" on a dead network.
            bool probeHijacked;
            bool sessionOnline = PortalClient.IsSessionOnline(cfg, site);
            bool reachable = PortalClient.HasInternet(cfg, out probeHijacked);
            // Trust a positive portal session unless traffic is definitely hijacked (portal
            // capture page). If every probe merely timed out (campus egress filtering / DNS
            // hiccup), treating that as offline caused login -> notify -> login loops all
            // evening even though the session was actually fine.
            if (!Alive(myGen)) return;
            // This is an inconclusive probe, not proof of internet access. Avoid an
            // unnecessary re-login storm if the portal still reports an active session.
            if (sessionOnline && !reachable && !probeHijacked && !forcedLogin)
            {
                SetStatus("uncertain", "门户会话在线，外网尚未验证", ip);
                offlineStreak = 0;
                return;
            }
            bool trulyOnline = reachable;
            if (sessionOnline && !reachable)
                Logger.Log(probeHijacked
                    ? "pseudo-online: chkstatus result=1 but probes still hijacked -> treat as offline"
                    : "session online; probes inconclusive (no portal hijack), trust portal session");

            if (sessionOnline && wired) lastWiredOnlineUtc = DateTime.UtcNow;

            if (trulyOnline)
            {
                offlineStreak = 0;
                nightBlocked = false;
                staleSession = false;
                staleSinceUtc = DateTime.MinValue;
                offlineSinceUtc = DateTime.MinValue;
                offlineFromOnline = false;
                offlineNotified = false;
                if (wired) lastWiredOnlineUtc = DateTime.UtcNow;
                SetStatus("online", (wired ? "有线已联网" : "WiFi 已联网") + (string.IsNullOrEmpty(ip) ? "" : "，IP " + ip), ip);
                Logger.Log("internet reachable (session=" + sessionOnline + "), no auth needed");
                if (hasLastOnline && !lastOnline)
                {
                    NotifyEdge("online", "校园网已恢复", "网络重新连接成功");
                }
                lastNotifyKind = "online";
                lastOnline = true;
                hasLastOnline = true;
                return;
            }

            // Portal says not authenticated (result=0) — kicked or session expired, even if a
            // probe still returns a hijacked 200 page. Re-authenticate.
            if (forcedLogin) Logger.Log("manual login requested");
            Logger.Log("session not authenticated (reachable=" + reachable + "), start auth");

            offlineStreak += 1;
            int waitSec = Backoff();
            // Defer the "offline" toast: a blink followed by an immediate automatic re-login
            // is not worth two popups. Alert only if the outage lasts or re-auth fails.
            if (offlineSinceUtc == DateTime.MinValue)
            {
                offlineSinceUtc = DateTime.UtcNow;
                offlineFromOnline = hasLastOnline && lastOnline;
            }
            double offlineSec = (DateTime.UtcNow - offlineSinceUtc).TotalSeconds;
            if (offlineSec >= 45 && !offlineNotified)
            {
                if (offlineFromOnline)
                    NotifyEdge("offline", "校园网掉线/被挤下线", "检测到未认证，正在自动重新认证");
                else if (!hasLastOnline)
                    NotifyEdge("offline", "校园网未认证", "网络不可用，正在尝试自动登录");
                offlineNotified = true;
            }
            lastOnline = false;
            hasLastOnline = true;
            Logger.Log("offline streak=" + offlineStreak + ", retry in " + waitSec + "s");

            staleSession = false;
            SetStatus("busy", linkLabel + " 正在重新认证", ip);
            LoginWithRetry(site, ip, mac, wired, myGen);
        }

        // Auto mode: hold off the WiFi fallback for a few seconds when the wired link just
        // dropped (or is still negotiating DHCP), so a brief wired flicker does not trigger a
        // doomed WiFi login attempt (512) while the wired session is still alive at the AC.
        // Returns the wired adapter if it came back in time, otherwise null (keep WiFi).
        private NetAdapter WaitWiredGrace(NetAdapter wifiFallback, int myGen)
        {
            bool recentlyOnline = lastWiredOnlineUtc != DateTime.MinValue
                && (DateTime.UtcNow - lastWiredOnlineUtc).TotalSeconds < 180;
            bool wiredNegotiating = false;
            try
            {
                foreach (NetAdapter a in NetUtil.ListAdapters())
                {
                    // Only our known wired NIC (the one we last used online) matters here; an
                    // unrelated spare NIC that happens to be up must not stall every cycle.
                    if (!a.IsWireless && a.Up && !string.IsNullOrEmpty(lastWiredName)
                        && string.Equals(a.Name, lastWiredName, StringComparison.OrdinalIgnoreCase))
                    {
                        wiredNegotiating = true;
                        break;
                    }
                }
            }
            catch { }
            if (!recentlyOnline && !wiredNegotiating) return null;

            Logger.Log("wired link down/negotiating (wasOnlineRecently=" + recentlyOnline + "), wait up to " + (WiredGraceMs / 1000) + "s before using WiFi");
            curLink = "wired";
            SetStatus("busy", "等待有线网络恢复…", "");
            int waited = 0;
            while (Alive(myGen) && waited < WiredGraceMs)
            {
                int step = Math.Min(1000, WiredGraceMs - waited);
                Thread.Sleep(step);
                waited += step;
                Heartbeat.Beat(false);
                if (!Alive(myGen)) return null; // Stop() during the grace wait: do not fall back to WiFi
                NetAdapter w = NetUtil.PickAdapter("auto");
                if (w != null && !w.IsWireless)
                {
                    Logger.Log("wired link is back after " + (waited / 1000) + "s, stay on wired");
                    return w;
                }
            }
            if (!Alive(myGen)) return null;
            Logger.Log("wired still unavailable after " + (WiredGraceMs / 1000) + "s, falling back to " + wifiFallback.Name);
            NetAdapter now = NetUtil.PickAdapter("auto");
            if (now != null && !now.IsWireless) return now;
            return null;
        }

        // Log (and make visible) the state of the other link so dual-connected
        // machines are easy to troubleshoot. Only one link is ever authenticated
        // at a time: same account logging in on the second link would kick the first.
        private void LogDualLinkNote(bool activeWired, NetAdapter active)
        {
            try
            {
                foreach (NetAdapter a in NetUtil.ListAdapters())
                {
                    if (!a.Up || string.IsNullOrEmpty(a.IPv4)) continue;
                    if (a.IsWireless != activeWired) continue; // only the link opposite to the active one
                    string key = (activeWired ? "w" : "l") + "|" + a.Name + "|" + a.IPv4 + "|" + active.Name;
                    if (key == lastDualNoteKey) continue;
                    lastDualNoteKey = key;
                    if (activeWired)
                        Logger.Log("note: WiFi also up (" + a.Name + " " + a.IPv4 + "), ignored while wired is active (avoids dual-login kick)");
                    else
                        Logger.Log("note: wired also up (" + a.Name + " " + a.IPv4 + "), but wireless-only mode is selected; unplug the cable or use auto if auth fails");
                }
            }
            catch { }
        }

        private bool EnsureWireless(NetAdapter adapter, ref string ip, ref string mac)
        {
            // netsh spawns a process each call: when we already have an IPv4 on the target SSID,
            // re-verify only every 2 minutes instead of every cycle.
            bool hasIp = !string.IsNullOrEmpty(ip);
            if (hasIp && (DateTime.UtcNow - lastSsidOkUtc).TotalSeconds < 120) return true;
            string ssid = CurrentSsidNetsh();
            // netsh SSID lookup may be restricted: if we already hold an IPv4, treat the
            // wireless link as associated and do not spam the connect command every cycle.
            if (hasIp && (string.IsNullOrEmpty(ssid) || ssid == cfg.ssid)) { lastSsidOkUtc = DateTime.UtcNow; return true; }
            if (!string.IsNullOrEmpty(ssid) && ssid == cfg.ssid) { lastSsidOkUtc = DateTime.UtcNow; return true; }
            lastSsidOkUtc = DateTime.MinValue;

            Logger.Log("wireless not on " + cfg.ssid + " (current=" + (string.IsNullOrEmpty(ssid) ? "none" : ssid) + "), trying saved profile");
            // connect via saved profile; netsh may be restricted (Win11 location permission / admin)
            string connOut = RunNetsh("wlan connect name=" + cfg.ssid + " ssid=" + cfg.ssid);
            if (!string.IsNullOrEmpty(connOut) && (DateTime.UtcNow - lastWifiHintUtc).TotalSeconds > 300)
            {
                lastWifiHintUtc = DateTime.UtcNow;
                string one = connOut.Replace("\r", " ").Replace("\n", " ");
                Logger.Log("wlan connect note: " + one.Substring(0, Math.Min(160, one.Length)));
            }
            Thread.Sleep(4000);
            NetAdapter wl = NetUtil.PickAdapter("wireless");
            if (wl != null)
            {
                string ip2 = wl.IPv4;
                string mac2 = GetMac(wl.Name);
                string ssid2 = CurrentSsidNetsh();
                bool onTarget = string.IsNullOrEmpty(ssid2) || ssid2 == cfg.ssid;
                if (!string.IsNullOrEmpty(ip2) && onTarget)
                {
                    ip = ip2;
                    mac = mac2;
                    Logger.Log("wifi connected, IP=" + ip);
                    NotifyEdge("wifi-connected", "WiFi 已连接", cfg.ssid + "（IP " + ip + "）");
                    return true;
                }
                if (!string.IsNullOrEmpty(ip2) && !onTarget)
                    Logger.Log("wireless attached to other network (" + ssid2 + "), waiting for " + cfg.ssid);
            }
            return false;
        }

        // Portal reply "512" (result=0, ret_code=1): the same account already has an active
        // session elsewhere (the other link or another terminal), so this login is refused.
        private static bool IsAlreadyOnlineMsg(string msg)
        {
            return msg != null && msg.Trim() == "512";
        }

        // Probe cadence while the account is online elsewhere: fast right after the 512
        // (a stale session often clears within seconds), slower if it lasts (e.g. a phone
        // keeps using the account) so the portal is not hammered.
        private int StaleWaitSec()
        {
            double mins = staleSinceUtc == DateTime.MinValue ? 0 : (DateTime.UtcNow - staleSinceUtc).TotalMinutes;
            if (mins < 2) return StaleRetrySec;
            if (mins < 10) return 30;
            return 60;
        }

        private void LoginWithRetry(PortalSite site, string ip, string mac, bool wired, int myGen)
        {
            bool alreadyOnline = false;
            for (int i = 1; i <= cfg.loginRetry; i++)
            {
                if (!Alive(myGen)) return; // stopped/restarted while authenticating: no further attempts
                Logger.Log("auth attempt " + i + "/" + cfg.loginRetry);
                LoginResult r = PortalClient.Login(cfg, site, ip, mac, wired);
                if (!Alive(myGen)) return; // stopped while the login request was in flight
                if (r.Ok)
                {
                    Logger.Log("auth response accepted");
                    Thread.Sleep(3000);
                    // Trust a real, non-hijacked internet probe after login: portal
                    // "success" alone can be a pseudo-online (traffic still hijacked, e.g.
                    // wrong operator suffix on WiFi). If probes merely time out (no portal
                    // hijack page), fall back to the portal session status instead of looping.
                    bool postHijacked;
                    bool onlineNow = PortalClient.HasInternet(cfg, out postHijacked);
                    if (!onlineNow)
                    {
                        Thread.Sleep(2500);
                        onlineNow = PortalClient.HasInternet(cfg, out postHijacked);
                    }
                    if (!onlineNow && !postHijacked && PortalClient.IsSessionOnline(cfg, site))
                    {
                        if (!Alive(myGen)) return;
                        Logger.Log("login accepted; portal session online, external probe inconclusive");
                        SetStatus("uncertain", "门户认证已接受，外网尚未验证", ip);
                        offlineStreak = 0;
                        nightBlocked = false;
                        staleSession = false;
                        return;
                    }
                    if (onlineNow)
                    {
                        if (!Alive(myGen)) return;
                        staleSession = false;
                        staleSinceUtc = DateTime.MinValue;
                        if (wired) lastWiredOnlineUtc = DateTime.UtcNow;
                        SetStatus("online", (wired ? "有线已联网" : "WiFi 已联网") + (string.IsNullOrEmpty(ip) ? "" : "，IP " + ip), ip);
                        NotifyEdge("online", "校园网已登录", "门户认证成功，网络已连接");
                        offlineStreak = 0;
                        nightBlocked = false;
                        offlineSinceUtc = DateTime.MinValue;
                        offlineFromOnline = false;
                        offlineNotified = false;
                        lastOnline = true;
                        hasLastOnline = true;
                        return;
                    }
                    Logger.Log("portal accepted the login but probes are still hijacked (pseudo-online), retry");
                }
                else
                {
                    string msg = r.Msg ?? "";
                    Logger.Log("auth rejected by portal");
                    // Campus network closes every night: the portal rejects any login with
                    // "本时段禁止上网". Retrying 3 times seconds apart is pointless -- break out
                    // and let the worker retry slowly (every 15 min) until the window reopens.
                    if (msg.IndexOf("本时段禁止上网", StringComparison.Ordinal) >= 0)
                    {
                        nightBlocked = true;
                        break;
                    }
                    // 512 = account still online elsewhere (other link / terminal). Retrying the
                    // login seconds apart cannot help; handle it as a "stale session" instead.
                    if (IsAlreadyOnlineMsg(msg))
                    {
                        alreadyOnline = true;
                        break;
                    }
                }
                if (i < cfg.loginRetry) Thread.Sleep(cfg.loginRetryDelayMs);
            }
            if (!Alive(myGen)) return;
            if (nightBlocked)
            {
                string retryLabel = NightRetryLabel();
                Logger.Log("auth blocked by portal: campus network closed for this period; retry every " + cfg.nightRetryIntervalSec + " sec");
                SetStatus("offline", (wired ? "有线" : "WiFi ") + "当前时段禁止上网，" + retryLabel + "后自动重试", ip);
                NotifyEdge("night-ban", "校园网当前时段禁止上网", "已进入校园网断网时段，将每 " + retryLabel + "自动重试");
                offlineSinceUtc = DateTime.MinValue;
                offlineFromOnline = false;
                offlineNotified = false;
                return;
            }
            if (alreadyOnline)
            {
                HandleAlreadyOnline(site, ip, mac, wired, myGen);
                return;
            }
            SetStatus("offline", (wired ? "有线" : "WiFi ") + "认证失败或未真正联网，将按退避策略重试", ip);
            // NotifyEdge: fires once when entering the "auth failed" state; silent while it repeats.
            NotifyEdge("login-fail", "校园网认证失败", wired ? "多次尝试均未成功，请检查账号密码或门户状态" : "多次尝试均未成功，请检查账号密码、运营商选择或门户状态");
            offlineNotified = true;
        }

        // 512 path: the account is still online on the other link (typical case: the wired NIC
        // flickered while the AC still holds our wired session) or on another terminal (phone).
        // 1) try to clear that stale session via the portal logout API (rate-limited);
        // 2) if it is still there, stop hammering the login and just probe at a low frequency
        //    (StaleRetrySec) until the session is released, then take over automatically.
        private void HandleAlreadyOnline(PortalSite site, string ip, string mac, bool wired, int myGen)
        {
            if (!Alive(myGen)) return;
            staleSession = true;
            if (staleSinceUtc == DateTime.MinValue) staleSinceUtc = DateTime.UtcNow;
            Logger.Log("auth reply 512: account is still online elsewhere (other link or terminal), stop login retries");

            if ((DateTime.UtcNow - lastStaleLogoutUtc).TotalSeconds >= StaleLogoutEverySec)
            {
                lastStaleLogoutUtc = DateTime.UtcNow;
                bool cleared = false;

                // (a) stale session on this same portal (e.g. left over from a crash/restart)
                LogoutResult lr = PortalClient.Logout(cfg, site, ip, mac, wired, ip);
                if (lr.Ok) cleared = true;

                // (b) auto mode on WiFi: the session may still be held by the wired portal after
                //     the cable/NIC dropped. Ask the wired portal to drop it.
                if (!cleared && !wired && cfg.netMode == "auto" && !string.IsNullOrEmpty(lastWiredIp)
                    && lastWiredOnlineUtc != DateTime.MinValue
                    && (DateTime.UtcNow - lastWiredOnlineUtc).TotalSeconds < 600)
                {
                    PortalSite wiredSite = PortalClient.SiteFor(cfg, true);
                    LogoutResult lw = PortalClient.Logout(cfg, wiredSite, ip, mac, false, lastWiredIp);
                    if (lw.Ok) cleared = true;
                }
                if (!Alive(myGen)) return;

                if (cleared)
                {
                    Logger.Log("stale session cleared by logout, retry login once");
                    LoginResult r = PortalClient.Login(cfg, site, ip, mac, wired);
                    if (!Alive(myGen)) return;
                    if (r.Ok)
                    {
                        Thread.Sleep(3000);
                        bool onlineNow = PortalClient.HasInternet(cfg);
                        if (!onlineNow)
                        {
                            Thread.Sleep(2500);
                            onlineNow = PortalClient.HasInternet(cfg);
                        }
                        if (onlineNow)
                        {
                            if (!Alive(myGen)) return;
                            Logger.Log("login succeeded after clearing the stale session");
                            staleSession = false;
                            staleSinceUtc = DateTime.MinValue;
                            offlineStreak = 0;
                            nightBlocked = false;
                            lastOnline = true;
                            hasLastOnline = true;
                            if (wired) lastWiredOnlineUtc = DateTime.UtcNow;
                            SetStatus("online", (wired ? "有线已联网" : "WiFi 已联网") + (string.IsNullOrEmpty(ip) ? "" : "，IP " + ip), ip);
                            NotifyEdge("online", "校园网已登录", "已清除旧会话，门户认证成功，网络已连接");
                            return;
                        }
                        Logger.Log("portal accepted the login after logout but probes are still hijacked");
                    }
                    else
                    {
                        Logger.Log("login after logout was still rejected: " + (r.Msg ?? ""));
                    }
                }
            }

            if (!Alive(myGen)) return;
            offlineStreak = 1; // keep the worker on the StaleRetrySec probe interval instead of growing backoff
            string where = wired ? "账号仍在线于其他终端，等待会话释放后自动重试" : "账号仍在线于有线端或其他终端，等待释放后自动登录";
            Logger.Log("waiting for the stale session to be released, probe every " + StaleWaitSec() + "s");
            SetStatus("offline", where, ip);
            NotifyEdge("online-elsewhere", "校园网账号在其他终端仍在线",
                wired ? "账号还在别处在线，已暂停重复认证，会话释放后会自动登录" : "有线端或手机可能仍占着账号，已暂停重复认证，会话释放后会自动接管 WiFi");
            offlineNotified = true;
        }

        private static string GetMac(string alias)
        {
            try
            {
                foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (string.Equals(ni.Name, alias, StringComparison.OrdinalIgnoreCase))
                    {
                        string mac = ni.GetPhysicalAddress().ToString();
                        return mac.ToUpper();
                    }
                }
            }
            catch { }
            return "000000000000";
        }

        private static string RunNetsh(string args)
        {
            // Run on a short-lived helper thread with a hard 10s cap so a stuck netsh
            // can never block the daemon's worker loop.
            string result = "";
            Thread t = new Thread(delegate()
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("netsh", args)
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Gbk,
                        StandardErrorEncoding = Gbk
                    };
                    using (Process p = Process.Start(psi))
                    {
                        string outp = p.StandardOutput.ReadToEnd();
                        string err = p.StandardError.ReadToEnd();
                        p.WaitForExit(8000);
                        result = (outp + " " + err).Trim();
                    }
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
            t.Join(10000);
            return result;
        }

        // best-effort current WLAN SSID via netsh (may be restricted)
        private static string CurrentSsidNetsh()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("netsh", "wlan show interfaces")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Gbk
                };
                using (Process p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(8000);
                    foreach (string line in outp.Split('\n'))
                    {
                        // Match only the "SSID" line (not "BSSID").
                        string t = line.Trim();
                        if (t.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                        {
                            int colon = line.IndexOf(':');
                            if (colon >= 0) return line.Substring(colon + 1).Trim();
                        }
                    }
                }
            }
            catch { }
            return "";
        }
    }
}

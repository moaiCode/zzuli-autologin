using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    public class DaemonEngine
    {
        private AppConfig cfg;
        private Thread worker;
        // netsh writes in the system ANSI code page (GBK on zh-CN Windows); decode with 936
        // explicitly so Chinese error hints are not mojibake in the log.
        private static readonly System.Text.Encoding Gbk = System.Text.Encoding.GetEncoding(936);
        private volatile bool running = false;
        private bool lastOnline = false;
        private bool hasLastOnline = false;
        private int offlineStreak = 0;
        private AppStatus status = new AppStatus();

        private volatile bool manualLogin = false;
        private volatile bool wakeRequested = false;
        private readonly object wakeLock = new object();
        private bool nightBlocked = false;          // portal said "本时段禁止上网" (campus network closed for the night)
        private const int NightRetrySec = 900;      // retry every 15 min while blocked (avoid hammering the portal)
        private readonly long myPid = Process.GetCurrentProcess().Id;
        private string lastNotifyKind = "";         // edge-triggered toast: only notify when the state actually changes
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
            cfg = config;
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
            cfg = config;
        }

        // Manually force a fresh check and authentication cycle. Wakes the worker immediately.
        public void RequestLogin()
        {
            manualLogin = true;
            offlineStreak = 0;
            nightBlocked = false;
            lastStaleLogoutUtc = DateTime.MinValue; // manual request: allow an immediate stale-session logout attempt
            Wake();
        }

        public void Start()
        {
            if (running) return;
            running = true;
            worker = new Thread(WorkerLoop) { IsBackground = true, Name = "ZzuliDaemon" };
            worker.Start();
        }

        public void Stop()
        {
            running = false;
            lock (wakeLock) { Monitor.Pulse(wakeLock); }
        }

        private void SetStatus(string state, string detail, string ip)
        {
            status.state = state;
            status.detail = detail;
            status.ip = ip ?? "";
            status.link = curLink;
            status.updatedAt = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
            status.heartbeat = Heartbeat.NowEpoch();
            status.pid = myPid;
            if (string.IsNullOrEmpty(status.startedAt)) status.startedAt = LoggerStatusStart();
            status.Save();
            if (StatusChanged != null) StatusChanged();
        }

        private static string LoggerStatusStart()
        {
            try { return Process.GetCurrentProcess().StartTime.ToString("yyyy/MM/dd HH:mm:ss"); }
            catch { return DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss"); }
        }

        private void WorkerLoop()
        {
            Logger.Log("===== daemon started (mode=" + cfg.netMode + ", pid=" + myPid + ") =====");
            SetStatus("busy", "守护进程已启动", "");
            Heartbeat.Beat(true);
            while (running)
            {
                try { Cycle(); }
                catch (Exception ex) { Logger.Log("cycle exception: " + ex.GetType().Name + ": " + ex.Message); }

                // Wait for the next round. Wrapped so an exception here can never silently
                // kill the worker thread (which would leave a live process with no login loop).
                try
                {
                    int waitSec;
                    if (nightBlocked) waitSec = NightRetrySec;
                    else if (!adapterReady) waitSec = cfg.wifiRetryIntervalSec;
                    else if (staleSession) waitSec = StaleWaitSec();
                    else if (offlineStreak > 0) waitSec = Backoff();
                    else waitSec = cfg.checkIntervalSec;
                    if (waitSec < 3) waitSec = 3;
                    Sleep(waitSec * 1000);
                }
                catch (Exception ex)
                {
                    Logger.Log("worker wait exception: " + ex.Message);
                    Thread.Sleep(5000);
                }
            }
            Logger.Log("===== daemon stopped =====");
        }

        private bool adapterReady = false;

        private int Backoff()
        {
            int idx = Math.Min(offlineStreak - 1, cfg.reconnectBackoffSec.Length - 1);
            return cfg.reconnectBackoffSec[idx];
        }

        private void Sleep(int ms)
        {
            int left = ms;
            lock (wakeLock)
            {
                while (running && left > 0)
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
                    Heartbeat.Beat(false); // keeps status.json heartbeat fresh during long waits
                }
            }
        }

        // Edge-triggered notifications: toast only when the reported state actually changes.
        // While the same state repeats (e.g. still failing every backoff cycle) stay silent.
        private void NotifyEdge(string kind, string title, string body)
        {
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

        private void Cycle()
        {
            bool forcedLogin = manualLogin;
            manualLogin = false;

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
                SetStatus("busy", "未检测到可用网卡", "");
                Logger.Log("no matching adapter for mode=" + cfg.netMode);
                return;
            }

            // Auto mode: a wired NIC can drop for a few seconds (USB NIC reset, DHCP renew, loose
            // cable) while the AC still holds our wired session. Falling back to WiFi right away
            // is pointless then -- the WiFi portal rejects the same account with 512 ("already
            // online"). Wait a short grace period for wired to come back before using WiFi.
            if (cfg.netMode == "auto" && adapter.IsWireless)
            {
                NetAdapter wiredBack = WaitWiredGrace(adapter);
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
            Logger.Log("using portal " + site.Portal + (wired ? " (wired)" : " (wireless)"));
            Logger.Log("link: " + linkLabel + " [" + adapter.Name + "] ip=" + ip + " mode=" + cfg.netMode);
            LogDualLinkNote(wired);

            // Real internet wins over the portal's session flag: chkstatus result=1 can be
            // reported while traffic is still hijacked (e.g. wireless logged in with the
            // wrong operator suffix), which previously showed "在线" on a dead network.
            bool sessionOnline = PortalClient.IsSessionOnline(cfg, site);
            bool reachable = PortalClient.HasInternet(cfg);
            bool trulyOnline = reachable;
            if (sessionOnline && !reachable)
                Logger.Log("pseudo-online: chkstatus result=1 but probes still hijacked -> treat as offline");

            if (sessionOnline && wired) lastWiredOnlineUtc = DateTime.UtcNow;

            if (trulyOnline)
            {
                offlineStreak = 0;
                nightBlocked = false;
                staleSession = false;
                staleSinceUtc = DateTime.MinValue;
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
            if (hasLastOnline && lastOnline)
            {
                NotifyEdge("offline", "校园网掉线/被挤下线", "检测到未认证，正在自动重新认证");
            }
            else if (!hasLastOnline)
            {
                NotifyEdge("offline", "校园网未认证", "网络不可用，正在尝试自动登录");
            }
            lastOnline = false;
            hasLastOnline = true;
            Logger.Log("offline streak=" + offlineStreak + ", retry in " + waitSec + "s");

            staleSession = false;
            SetStatus("busy", linkLabel + " 正在重新认证", ip);
            LoginWithRetry(site, ip, mac, wired);
        }

        // Auto mode: hold off the WiFi fallback for a few seconds when the wired link just
        // dropped (or is still negotiating DHCP), so a brief wired flicker does not trigger a
        // doomed WiFi login attempt (512) while the wired session is still alive at the AC.
        // Returns the wired adapter if it came back in time, otherwise null (keep WiFi).
        private NetAdapter WaitWiredGrace(NetAdapter wifiFallback)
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
            while (running && waited < WiredGraceMs)
            {
                int step = Math.Min(1000, WiredGraceMs - waited);
                Thread.Sleep(step);
                waited += step;
                Heartbeat.Beat(false);
                if (!running) break;
                NetAdapter w = NetUtil.PickAdapter("auto");
                if (w != null && !w.IsWireless)
                {
                    Logger.Log("wired link is back after " + (waited / 1000) + "s, stay on wired");
                    return w;
                }
            }
            Logger.Log("wired still unavailable after " + (WiredGraceMs / 1000) + "s, falling back to " + wifiFallback.Name);
            NetAdapter now = NetUtil.PickAdapter("auto");
            if (now != null && !now.IsWireless) return now;
            return null;
        }

        // Log (and make visible) the state of the other link so dual-connected
        // machines are easy to troubleshoot. Only one link is ever authenticated
        // at a time: same account logging in on the second link would kick the first.
        private void LogDualLinkNote(bool activeWired)
        {
            try
            {
                foreach (NetAdapter a in NetUtil.ListAdapters())
                {
                    if (!a.Up || string.IsNullOrEmpty(a.IPv4)) continue;
                    if (a.IsWireless != activeWired) continue; // only the link opposite to the active one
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
            string ssid = CurrentSsidNetsh();
            // netsh SSID lookup may be restricted: if we already hold an IPv4, treat the
            // wireless link as associated and do not spam the connect command every cycle.
            bool hasIp = !string.IsNullOrEmpty(ip);
            if (hasIp && (string.IsNullOrEmpty(ssid) || ssid == cfg.ssid)) return true;
            if (!string.IsNullOrEmpty(ssid) && ssid == cfg.ssid) return true;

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

        private void LoginWithRetry(PortalSite site, string ip, string mac, bool wired)
        {
            bool alreadyOnline = false;
            for (int i = 1; i <= cfg.loginRetry; i++)
            {
                Logger.Log("auth attempt " + i + "/" + cfg.loginRetry);
                LoginResult r = PortalClient.Login(cfg, site, ip, mac, wired);
                if (r.Ok)
                {
                    Logger.Log("auth response accepted: " + r.Raw);
                    Thread.Sleep(3000);
                    // Trust only a real, non-hijacked internet probe after login: portal
                    // "success" alone can be a pseudo-online (traffic still hijacked, e.g.
                    // wrong operator suffix on WiFi).
                    bool onlineNow = PortalClient.HasInternet(cfg);
                    if (!onlineNow)
                    {
                        Thread.Sleep(2500);
                        onlineNow = PortalClient.HasInternet(cfg);
                    }
                    if (onlineNow)
                    {
                        staleSession = false;
                        staleSinceUtc = DateTime.MinValue;
                        if (wired) lastWiredOnlineUtc = DateTime.UtcNow;
                        SetStatus("online", (wired ? "有线已联网" : "WiFi 已联网") + (string.IsNullOrEmpty(ip) ? "" : "，IP " + ip), ip);
                        NotifyEdge("online", "校园网已登录", "门户认证成功，网络已连接");
                        offlineStreak = 0;
                        nightBlocked = false;
                        lastOnline = true;
                        hasLastOnline = true;
                        return;
                    }
                    Logger.Log("portal accepted the login but probes are still hijacked (pseudo-online), retry");
                }
                else
                {
                    string msg = r.Msg ?? "";
                    Logger.Log("auth failed: " + msg);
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
            if (nightBlocked)
            {
                int mins = NightRetrySec / 60;
                Logger.Log("auth blocked by portal: campus network closed for this period; retry every " + mins + " min");
                SetStatus("offline", (wired ? "有线" : "WiFi ") + "当前时段禁止上网，" + mins + " 分钟后自动重试", ip);
                NotifyEdge("night-ban", "校园网当前时段禁止上网", "已进入校园网断网时段，将每 " + mins + " 分钟自动重试");
                return;
            }
            if (alreadyOnline)
            {
                HandleAlreadyOnline(site, ip, mac, wired);
                return;
            }
            SetStatus("offline", (wired ? "有线" : "WiFi ") + "认证失败或未真正联网，将按退避策略重试", ip);
            // NotifyEdge: fires once when entering the "auth failed" state; silent while it repeats.
            NotifyEdge("login-fail", "校园网认证失败", wired ? "多次尝试均未成功，请检查账号密码或门户状态" : "多次尝试均未成功，请检查账号密码、运营商选择或门户状态");
        }

        // 512 path: the account is still online on the other link (typical case: the wired NIC
        // flickered while the AC still holds our wired session) or on another terminal (phone).
        // 1) try to clear that stale session via the portal logout API (rate-limited);
        // 2) if it is still there, stop hammering the login and just probe at a low frequency
        //    (StaleRetrySec) until the session is released, then take over automatically.
        private void HandleAlreadyOnline(PortalSite site, string ip, string mac, bool wired)
        {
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

                if (cleared)
                {
                    Logger.Log("stale session cleared by logout, retry login once");
                    LoginResult r = PortalClient.Login(cfg, site, ip, mac, wired);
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

            offlineStreak = 1; // keep the worker on the StaleRetrySec probe interval instead of growing backoff
            string where = wired ? "账号仍在线于其他终端，等待会话释放后自动重试" : "账号仍在线于有线端或其他终端，等待释放后自动登录";
            Logger.Log("waiting for the stale session to be released, probe every " + StaleWaitSec() + "s");
            SetStatus("offline", where, ip);
            NotifyEdge("online-elsewhere", "校园网账号在其他终端仍在线",
                wired ? "账号还在别处在线，已暂停重复认证，会话释放后会自动登录" : "有线端或手机可能仍占着账号，已暂停重复认证，会话释放后会自动接管 WiFi");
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
                    Process p = Process.Start(psi);
                    string outp = p.StandardOutput.ReadToEnd();
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(8000);
                    result = (outp + " " + err).Trim();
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
                Process p = Process.Start(psi);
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
            catch { }
            return "";
        }
    }
}

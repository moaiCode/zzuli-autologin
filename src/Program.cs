using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ZzuliApp
{
    static class Program
    {
        private const string MutexName = "ZzuliAutoLogin-SingleInstance";
        private const int HeartbeatStaleSec = 900; // watchdog restarts a hung instance after 15 min of no heartbeat
        private static Mutex mutex;

        [STAThread]
        static void Main()
        {
            // 允许 TLS 1.2（.NET 4.0 目标默认只有 TLS 1.0，测速等 HTTPS 请求会被拒绝）
            try { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)(3072 | 768 | 192); }
            catch { try { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072; } catch { } }

            // Watchdog mode: launched by the per-user scheduled task every few minutes.
            string[] startupArgs = Environment.GetCommandLineArgs();
            foreach (string a in startupArgs)
            {
                if (string.Equals(a, "--watchdog", StringComparison.OrdinalIgnoreCase))
                {
                    RunWatchdog();
                    return;
                }
            }

            // An active update/install owns the program directory; do not start a second copy.
            if (UpdateLock.IsActive(Paths.UpdateLockPath)) return;

            // single instance
            bool created;
            mutex = new Mutex(true, MutexName, out created);
            if (!created)
            {
                // another instance running; exit quietly
                return;
            }
            // 正常启动：清除上次主动退出的标记，恢复看门狗拉起能力
            try { if (File.Exists(Paths.QuitMarkerPath)) File.Delete(Paths.QuitMarkerPath); } catch { }
            UpdateLock.CleanupStale(Paths.UpdateLockPath);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                Logger.Log("ui exception: " + e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Logger.Log("unhandled exception: " + e.ExceptionObject);
            };

            AppConfig cfg = AppConfig.Load();
            Logger.SetSecrets(cfg.username, cfg.password);
            Notifier.RegisterAppIdentity();

            // default autostart: register on first run if setting is enabled
            AutoStart.QueueApply(null);

            DaemonEngine daemon = new DaemonEngine(cfg);
            Logger.Log("app launched; version=" + AppInfo.Version + "; pid=" + Process.GetCurrentProcess().Id + "; autostart=" + cfg.autoStart + " keepAlive=" + cfg.keepAlive + " mode=" + cfg.netMode);
            StatusStore.Publish(new AppStatus { state = "unknown", detail = "等待检测", pid = Process.GetCurrentProcess().Id,
                startedAt = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss"), heartbeat = Heartbeat.NowEpoch(), daemonRunning = false });
            Heartbeat.Beat(true);
            // 首次使用（未配置账号）时先不启动守护线程，由登录引导页完成认证后再启动。
            // 关闭“自动保持连接”时不启动持续守护循环，由界面做一次轻量手动检测。
            if (cfg.HasAccount() && cfg.keepAlive) daemon.Start();

            try
            {
                Application.Run(new MainForm(cfg, daemon));
            }
            finally
            {
                Logger.Log("app exited");
                try { mutex.ReleaseMutex(); } catch { }
            }
        }

        // Watchdog:
        // - main instance alive + heartbeat fresh  -> do nothing
        // - main instance alive + heartbeat stale -> kill and restart (hung / worker dead)
        // - main instance gone                    -> start it again (crashed / killed)
        private static void RunWatchdog()
        {
            try
            {
                // 用户主动退出并停止服务后不再拉起，直到用户下次正常启动（启动时清除标记）
                if (File.Exists(Paths.QuitMarkerPath)) return;
                if (UpdateLock.IsActive(Paths.UpdateLockPath)) return;
                UpdateLock.CleanupStale(Paths.UpdateLockPath);
                AppConfig policy = AppConfig.LoadStrict();
                if (policy == null || !policy.HasAccount() || !policy.autoStart || !policy.keepAlive) return;
                Mutex existing;
                if (Mutex.TryOpenExisting(MutexName, out existing))
                {
                    using (existing)
                    {
                        AppStatus st = AppStatus.Load();
                        long age = Heartbeat.NowEpoch() - st.heartbeat;
                        // Legacy builds have no heartbeat field (<=0): treat as alive, never kill them.
                        if (st.heartbeat <= 0 || age <= HeartbeatStaleSec) return;
                        if (File.Exists(Paths.QuitMarkerPath)) return;
                        Logger.Log("watchdog: heartbeat stale (" + age + "s old), killing hung instance pid=" + st.pid);
                        if (!KillMainInstance(st.pid)) return;
                    }
                }
                if (!File.Exists(Paths.QuitMarkerPath)) StartMainExe("watchdog: main process missing, relaunched");
            }
            catch (Exception ex)
            {
                Logger.Log("watchdog exception: " + ex.Message);
            }
        }

        // Never terminate unrelated executables that happen to have the same filename.
        private static bool KillMainInstance(long pid)
        {
            if (pid <= 0 || pid > int.MaxValue || pid == Process.GetCurrentProcess().Id) return false;
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    if (!string.Equals(Path.GetFullPath(p.MainModule.FileName), Path.GetFullPath(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Log("watchdog: stale pid/path mismatch; no process terminated");
                        return false;
                    }
                    p.Kill();
                    return p.WaitForExit(3000);
                }
            }
            catch (ArgumentException) { return true; } // target exited meanwhile
            catch (Exception ex) { Logger.Log("watchdog termination failed: " + ex.GetType().Name); return false; }
        }

        private static void StartMainExe(string logMsg)
        {
            try
            {
                string exe = Application.ExecutablePath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) exe = typeof(Program).Assembly.Location;
                ProcessStartInfo psi = new ProcessStartInfo(exe);
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                Process.Start(psi);
                Logger.Log(logMsg + " (" + exe + ")");
            }
            catch (Exception ex)
            {
                Logger.Log("watchdog start failed: " + ex.Message);
            }
        }
    }
}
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

            // single instance
            bool created;
            mutex = new Mutex(true, MutexName, out created);
            if (!created)
            {
                // another instance running; exit quietly
                return;
            }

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
            Notifier.RegisterAppIdentity();

            // default autostart: register on first run if setting is enabled
            if (cfg.autoStart) AutoStart.Register(cfg.keepAlive); else AutoStart.Unregister();

            DaemonEngine daemon = new DaemonEngine(cfg);
            Logger.Log("app launched; pid=" + Process.GetCurrentProcess().Id + "; autostart=" + cfg.autoStart + " keepAlive=" + cfg.keepAlive + " mode=" + cfg.netMode);
            Heartbeat.Beat(true);
            // 首次使用（未配置账号）时先不启动守护线程，由登录引导页完成认证后再启动。
            if (cfg.HasAccount()) daemon.Start();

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
                Mutex existing;
                if (Mutex.TryOpenExisting(MutexName, out existing))
                {
                    using (existing)
                    {
                        AppStatus st = AppStatus.Load();
                        long age = Heartbeat.NowEpoch() - st.heartbeat;
                        // Legacy builds have no heartbeat field (<=0): treat as alive, never kill them.
                        if (st.heartbeat <= 0 || age <= HeartbeatStaleSec) return;
                        Logger.Log("watchdog: heartbeat stale (" + age + "s old), killing hung instance pid=" + st.pid);
                        KillAllMainInstances();
                    }
                }
                StartMainExe("watchdog: main process missing, relaunched");
            }
            catch (Exception ex)
            {
                Logger.Log("watchdog exception: " + ex.Message);
            }
        }

        private static void KillAllMainInstances()
        {
            try
            {
                int self = Process.GetCurrentProcess().Id;
                string name = Path.GetFileNameWithoutExtension(Application.ExecutablePath);
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (p.Id == self) continue;
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                    catch { }
                }
                Thread.Sleep(800);
            }
            catch { }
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
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ZzuliApp
{
    // "开机自启" 注册两样东西（都是当前用户级别，无需管理员）：
    // 1) HKCU\...\Run  — 登录后启动主程序（加载配置与界面/托盘）
    // 2) 计划任务 ZzuliAutoLoginWatchdog — 每 3 分钟运行一次 "exe --watchdog"，
    //    主程序被结束时自动拉起；若主程序卡死（心跳超时）也会被重启。
    public static class AutoStart
    {
        private const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string ValueName = "ZzuliAutoLogin";
        private const string TaskName = "ZzuliAutoLoginWatchdog";

        private static readonly object policyGate = new object();
        // Re-read current preferences within the serialized operation, so a delayed task
        // never overwrites a newer setting. No schtasks wait on the settings UI thread.
        public static void QueueApply(Action<bool> completed)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                lock (policyGate)
                {
                    if (File.Exists(Paths.QuitMarkerPath)) return;
                    if (UpdateLock.IsActive(Paths.UpdateLockPath)) return;
                    UpdateLock.CleanupStale(Paths.UpdateLockPath);
                    AppConfig c = AppConfig.LoadStrict();
                    ok = c != null && c.HasAccount() && c.autoStart ? Register(c.keepAlive) : Unregister();
                }
                if (completed != null) { try { completed(ok); } catch { } }
            });
        }

        public static bool IsRegistered()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (k == null) return false;
                    return k.GetValue(ValueName) != null;
                }
            }
            catch { return false; }
        }

        public static bool Register() { return Register(true); }

        // The persisted preference is distinct from whether Windows accepted registration.
        public static bool Register(bool withWatchdog)
        {
            bool ok = false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k != null)
                    {
                        string value = "\"" + CurrentExe() + "\"";
                        k.SetValue(ValueName, value);
                        ok = string.Equals(k.GetValue(ValueName) as string, value, StringComparison.Ordinal);
                    }
                }
            }
            catch (Exception ex) { Logger.Log("autostart registration failed: " + ex.GetType().Name); }
            bool taskOk = withWatchdog ? EnsureWatchdogTask() : RemoveWatchdogTask();
            return ok && taskOk;
        }

        public static bool Unregister()
        {
            bool ok = true;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k != null) { k.DeleteValue(ValueName, false); ok = k.GetValue(ValueName) == null; }
                }
            }
            catch (Exception ex) { ok = false; Logger.Log("autostart removal failed: " + ex.GetType().Name); }
            return RemoveWatchdogTask() && ok;
        }

        public static bool EnsureWatchdogTask()
        {
            string exe = CurrentExe();
            if (string.IsNullOrEmpty(exe)) return false;
            string tr = "/Create /F /SC MINUTE /MO 3 /TN \"" + TaskName + "\" /TR \"" + "\\\"" + exe + "\\\" --watchdog\"";
            return RunSchtasks(tr) == 0;
        }

        public static bool RemoveWatchdogTask()
        {
            lock (policyGate) { return RemoveWatchdogTaskLocked(); }
        }

        private static bool RemoveWatchdogTaskLocked()
        {
            int result = RunSchtasks("/Delete /F /TN \"" + TaskName + "\"");
            if (result == 0) return true;
            // A nonzero schtasks exit code does not distinguish missing from access denied.
            // Ask Task Scheduler COM directly; only confirmed not-found is a success.
            object service = null, folder = null, task = null;
            try
            {
                Type t = Type.GetTypeFromProgID("Schedule.Service");
                if (t == null) return false;
                service = Activator.CreateInstance(t);
                t.InvokeMember("Connect", BindingFlags.InvokeMethod, null, service, new object[0]);
                folder = t.InvokeMember("GetFolder", BindingFlags.InvokeMethod, null, service, new object[] { "\\" });
                task = folder.GetType().InvokeMember("GetTask", BindingFlags.InvokeMethod, null, folder, new object[] { TaskName });
                return false;
            }
            catch (Exception ex)
            {
                Exception inner = ex;
                while (inner.InnerException != null) inner = inner.InnerException;
                COMException com = inner as COMException;
                return com != null && com.ErrorCode == unchecked((int)0x80070002);
            }
            finally
            {
                foreach (object obj in new object[] { task, folder, service })
                    if (obj != null && Marshal.IsComObject(obj)) { try { Marshal.ReleaseComObject(obj); } catch { } }
            }
        }

        private static int RunSchtasks(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch { }
                        Logger.Log("scheduled task operation timed out");
                        return -1;
                    }
                    if (p.ExitCode != 0) Logger.Log("scheduled task operation exit code=" + p.ExitCode);
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { Logger.Log("scheduled task operation failed: " + ex.GetType().Name); return -1; }
        }

        private static string CurrentExe()
        {
            try
            {
                string exe = System.Windows.Forms.Application.ExecutablePath;
                if (!string.IsNullOrEmpty(exe)) return exe;
            }
            catch { }
            string[] args = Environment.GetCommandLineArgs();
            return args.Length > 0 ? args[0] : "";
        }
    }
}
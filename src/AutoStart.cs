using System;
using System.Diagnostics;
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

        public static void Register()
        {
            Register(true);
        }

        // keepAlive=false：只注册开机自启（Run 项），同时移除看门狗计划任务，
        // 这样用户关闭/退出软件后不会再有服务被拉起。
        public static void Register(bool withWatchdog)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k != null) k.SetValue(ValueName, "\"" + CurrentExe() + "\"");
                }
            }
            catch { }
            if (withWatchdog) EnsureWatchdogTask(); else RemoveWatchdogTask();
        }

        public static void Unregister()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k != null) k.DeleteValue(ValueName, false);
                }
            }
            catch { }
            RemoveWatchdogTask();
        }

        // Registered again on every launch so a moved exe path or a deleted task self-heals.
        public static void EnsureWatchdogTask()
        {
            string exe = CurrentExe();
            if (string.IsNullOrEmpty(exe)) return;
            string tr = "/Create /F /SC MINUTE /MO 3 /TN \"" + TaskName + "\" /TR \"\\\"" + exe + "\\\" --watchdog\"";
            RunSchtasks(tr);
        }

        public static void RemoveWatchdogTask()
        {
            RunSchtasks("/Delete /F /TN \"" + TaskName + "\"");
        }

        private static void RunSchtasks(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process p = Process.Start(psi);
                p.WaitForExit(8000);
            }
            catch { }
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
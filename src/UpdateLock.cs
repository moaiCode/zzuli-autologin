using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace ZzuliApp
{
    // A lock written by ZzuliUpdater (or Setup/Uninstaller) while replacing program files.
    // The lock contains the owner process id. Stale locks are ignored and cleaned up, so a
    // crashed update can never permanently disable the watchdog/autostart.
    internal static class UpdateLock
    {
        private static bool IsOwnerProcessName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("ZzuliUpdater", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ZzuliAutoLogin", StringComparison.OrdinalIgnoreCase) >= 0
                || name.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsActive(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                string text = File.ReadAllText(path).Trim();
                int pid;
                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid) || pid <= 0) return false;
                using (Process p = Process.GetProcessById(pid))
                {
                    if (p.HasExited) return false;
                    return IsOwnerProcessName(p.ProcessName);
                }
            }
            catch { return false; }
        }

        public static void Write(string path, int pid)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, pid.ToString(CultureInfo.InvariantCulture));
            }
            catch { }
        }

        public static void Delete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }

        public static void CleanupStale(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path) && !IsActive(path)) File.Delete(path);
            }
            catch { }
        }
    }
}

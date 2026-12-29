using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    public static class Logger
    {
        private static readonly object logGate = new object();
        private static string[] secrets = new string[0];
        public static void SetSecrets(string account, string password)
        {
            lock (logGate)
            {
                // Remember recent secrets for in-flight responses; never write them to disk.
                List<string> all = new List<string>(secrets);
                foreach (string value in new string[] { account, password })
                    if (!string.IsNullOrEmpty(value) && !all.Contains(value)) all.Add(value);
                if (all.Count > 12) all.RemoveRange(0, all.Count - 12);
                all.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
                secrets = all.ToArray();
            }
        }

        public static string Redact(string value)
        {
            string result = value ?? "";
            lock (logGate)
                foreach (string secret in secrets)
                {
                    if (secret.Length == 0) continue;
                    result = result.Replace(secret, "[redacted]");
                    string escaped = Uri.EscapeDataString(secret);
                    if (escaped != secret) result = result.Replace(escaped, "[redacted]");
                }
            return result;
        }

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Paths.AppDir);
                string line = "[" + DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + "] " + Redact(msg);
                try
                {
                    if (File.Exists(Paths.LogPath) && new FileInfo(Paths.LogPath).Length > 200 * 1024)
                    {
                        string old = File.ReadAllText(Paths.LogPath);
                        File.WriteAllText(Paths.LogPath, old.Substring(Math.Max(0, old.Length - 50 * 1024)));
                    }
                }
                catch { }
                File.AppendAllText(Paths.LogPath, line + "\r\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    public class AppStatus
    {
        public string state = "unknown"; // online | busy | offline
        public string detail = "";
        public string ip = "";
        public string link = "";         // wired | wifi
        public string updatedAt = "";
        // Self-heal metadata: refreshed by the daemon every few seconds while alive.
        // The watchdog task uses heartbeat to tell "running" from "hung/dead".
        public long heartbeat = 0; // unix epoch seconds
        public long pid = 0;
        public string startedAt = "";
        // 守护/自动保持连接是否正在运行（与真实联网 state 分离）
        public bool daemonRunning = false;

        public AppStatus Clone()
        {
            AppStatus c = new AppStatus();
            c.state = state;
            c.detail = detail;
            c.ip = ip;
            c.link = link;
            c.updatedAt = updatedAt;
            c.heartbeat = heartbeat;
            c.pid = pid;
            c.startedAt = startedAt;
            c.daemonRunning = daemonRunning;
            return c;
        }

        public static AppStatus Load()
        {
            return LoadFromDisk();
        }

        // Reads status.json from disk (used by the watchdog process and as the cold-start fallback).
        public static AppStatus LoadFromDisk()
        {
            AppStatus s = new AppStatus();
            try
            {
                if (File.Exists(Paths.StatusPath))
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    AppStatus parsed = ser.Deserialize<AppStatus>(File.ReadAllText(Paths.StatusPath, System.Text.Encoding.UTF8));
                    if (parsed != null) s = parsed;
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            StatusStore.Publish(this);
        }
    }

    // In-process single source of truth for status.json.
    // The daemon (writer), heartbeat and the UI (reader) all live in the same process, so the UI
    // does not need to re-read and re-parse the file every 2 seconds; the watchdog runs in a
    // separate process and still reads status.json from disk.
    public static class StatusStore
    {
        private static readonly object gate = new object();
        private static readonly JavaScriptSerializer ser = new JavaScriptSerializer();
        private static AppStatus latest;
        private static bool loaded;

        public static void Publish(AppStatus s)
        {
            if (s == null) return;
            lock (gate)
            {
                latest = s.Clone();
                loaded = true;
                WriteFile(latest);
            }
        }

        public static AppStatus Peek()
        {
            lock (gate)
            {
                if (!loaded)
                {
                    latest = AppStatus.LoadFromDisk();
                    loaded = true;
                }
                return latest == null ? new AppStatus() : latest.Clone();
            }
        }

        // Update only the heartbeat/liveness fields and persist (no re-read/deserialize of the file).
        public static void Beat(long now, long pid)
        {
            lock (gate)
            {
                if (!loaded || latest == null)
                {
                    latest = AppStatus.LoadFromDisk();
                    loaded = true;
                }
                if (latest.heartbeat == now) return;
                latest.heartbeat = now;
                latest.pid = pid;
                if (string.IsNullOrEmpty(latest.startedAt)) latest.startedAt = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
                WriteFile(latest);
            }
        }

        private static void WriteFile(AppStatus s)
        {
            try
            {
                Directory.CreateDirectory(Paths.AppDir);
                string tmp = Paths.StatusPath + ".tmp";
                try
                {
                    File.WriteAllText(tmp, ser.Serialize(s), System.Text.Encoding.UTF8);
                    if (File.Exists(Paths.StatusPath)) File.Replace(tmp, Paths.StatusPath, null, true);
                    else File.Move(tmp, Paths.StatusPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }
            catch { }
        }
    }

    // Keeps status.json's "heartbeat" field fresh so an external watchdog can tell
    // whether the daemon is still alive and responsive.
    public static class Heartbeat
    {
        private static long lastBeat = 0;

        public static long NowEpoch()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        // force=false: at most once every 10 seconds.
        public static void Beat(bool force)
        {
            long now = NowEpoch();
            if (!force && now - lastBeat < 10) return;
            lastBeat = now;
            try { StatusStore.Beat(now, System.Diagnostics.Process.GetCurrentProcess().Id); }
            catch { }
        }
    }

    // Give pages back to the OS when the window is sitting in the tray.
    // SetProcessWorkingSetSize(-1,-1) only trims the resident set (pages are still in the pagefile,
    // re-faulted on demand); the managed heap stays intact so there is no re-JIT or re-init cost.
    public static class MemoryTrim
    {
        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr min, IntPtr max);

        private static DateTime lastTrimUtc = DateTime.MinValue;

        public static void Trim()
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                if ((now - lastTrimUtc).TotalMilliseconds < 20000) return; // never trim more than once per 20s
                lastTrimUtc = now;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                using (System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess())
                    SetProcessWorkingSetSize(p.Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }
    }
}
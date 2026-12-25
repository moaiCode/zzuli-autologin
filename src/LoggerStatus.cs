using System;
using System.IO;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    public static class Logger
    {
        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Paths.AppDir);
                string line = "[" + DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + "] " + msg;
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

        public static AppStatus Load()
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
            try
            {
                Directory.CreateDirectory(Paths.AppDir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.WriteAllText(Paths.StatusPath, ser.Serialize(this), System.Text.Encoding.UTF8);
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
            try
            {
                AppStatus s = AppStatus.Load();
                s.heartbeat = now;
                if (s.pid <= 0) s.pid = System.Diagnostics.Process.GetCurrentProcess().Id;
                if (string.IsNullOrEmpty(s.startedAt)) s.startedAt = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
                s.Save();
            }
            catch { }
        }
    }
}

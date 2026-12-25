using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    // Persisted application settings. Stored as JSON in %APPDATA%\ZzuliAutoLogin\config.json
    public class AppConfig
    {
        public string ssid = "zzuli-student";
        public string portal = "http://10.168.6.10";          // wireless portal
        public string portalApi = "http://10.168.6.10:801";
        public string portalWired = "http://10.30.1.19";    // wired portal (separate Dr.COM)
        public string portalWiredApi = "http://10.30.1.19:801";

        public string username = "";
        public string password = "";
        // Wireless operator suffix only (wired portal has no operator).
        // Values offered by the wireless login page (pc.js ISP_select):
        //   "@zzulis" 校园网 | "@cmcc" 中国移动 | "@unicom" 中国联通 | "@telecom" 中国电信 | "@other" 校园单宽
        public string accountSuffix = "@zzulis";

        // auto | wireless | wired
        public string netMode = "auto";

        public bool autoStart = true;
        public bool notifyEnabled = true;

        // UI 改版新增设置
        public bool keepAlive = true;          // 始终保持网络连接（关闭后：退出软件即停止全部服务）
        public string theme = "system";         // system | light | dark
        public bool notifyOnline = true;        // 登录成功
        public bool notifyOffline = true;       // 掉线 / 断网
        public bool notifyFail = true;          // 认证失败
        public bool notifyNight = true;         // 夜间禁网
        public bool notifyWifi = true;          // WiFi 自动重连
        public bool notifySound = false;        // 通知提示音

        public int checkIntervalSec = 60;
        public int wifiRetryIntervalSec = 15;
        public int probeTimeoutMs = 6000;
        public int loginRetry = 3;
        public int loginRetryDelayMs = 4000;
        public int notifyCooldownSec = 120;
        public int[] reconnectBackoffSec = new int[] { 15, 30, 60, 120, 300 };
        public List<string> probeUrls = new List<string>(new string[] {
            "http://www.msftconnecttest.com/connecttest.txt",
            "http://www.baidu.com",
            "http://1.1.1.1"
        });

        public static AppConfig Load()
        {
            string path = Paths.ConfigPath;
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, System.Text.Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    AppConfig c = ser.Deserialize<AppConfig>(json);
                    if (c == null) return new AppConfig();
                    c.ApplyDefaults();
                    return c;
                }
            }
            catch { }
            return new AppConfig();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Paths.AppDir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(this);
                File.WriteAllText(Paths.ConfigPath, json, System.Text.Encoding.UTF8);
            }
            catch { }
        }

        private void ApplyDefaults()
        {
            if (probeUrls == null || probeUrls.Count == 0)
                probeUrls = new List<string>(new string[] {
                    "http://www.msftconnecttest.com/connecttest.txt",
                    "http://www.baidu.com",
                    "http://1.1.1.1" });
            if (reconnectBackoffSec == null || reconnectBackoffSec.Length == 0)
                reconnectBackoffSec = new int[] { 15, 30, 60, 120, 300 };
            if (string.IsNullOrEmpty(netMode)) netMode = "auto";
            if (theme != "light" && theme != "dark" && theme != "system") theme = "system";
            if (checkIntervalSec < 10) checkIntervalSec = 10;
            if (checkIntervalSec > 3600) checkIntervalSec = 3600;
            if (notifyCooldownSec < 0) notifyCooldownSec = 0;
            if (notifyCooldownSec > 86400) notifyCooldownSec = 86400;
            if (string.IsNullOrEmpty(ssid)) ssid = "zzuli-student";
            if (string.IsNullOrEmpty(portal)) portal = "http://10.168.6.10";
            if (string.IsNullOrEmpty(portalApi)) portalApi = "http://10.168.6.10:801";
            if (string.IsNullOrEmpty(portalWired)) portalWired = "http://10.30.1.19";
            if (string.IsNullOrEmpty(portalWiredApi)) portalWiredApi = "http://10.30.1.19:801";
            // Operator suffix: keep only the values the wireless login page actually offers.
            // Migrate legacy values (old homepage carrier JSON: "" / "@dx" / "@lt") to the
            // current login page suffixes. Without "@zzulis" the portal replies 认证成功 but
            // never opens traffic for the campus network.
            if (string.IsNullOrEmpty(accountSuffix)) accountSuffix = "@zzulis";
            if (accountSuffix == "@dx") accountSuffix = "@telecom";
            if (accountSuffix == "@lt") accountSuffix = "@unicom";
            if (accountSuffix != "@zzulis" && accountSuffix != "@cmcc" && accountSuffix != "@unicom" && accountSuffix != "@telecom" && accountSuffix != "@other")
                accountSuffix = "@zzulis";
        }

        public bool HasAccount()
        {
            return !string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password);
        }

        // 通知分项开关：kind 与 DaemonEngine.NotifyEdge 中的种类一致
        public bool NotifyKindEnabled(string kind)
        {
            switch (kind)
            {
                case "online": return notifyOnline;
                case "offline": return notifyOffline;
                case "login-fail": return notifyFail;
                case "online-elsewhere": return notifyFail;
                case "night-ban": return notifyNight;
                case "wifi-connected": return notifyWifi;
                default: return true;
            }
        }

        // operator label -> portal suffix (wireless only). Source of truth: the wireless
        // login page ISP_select options (@zzulis/@cmcc/@unicom/@telecom/@other).
        public static string OperatorSuffix(string label)
        {
            switch (label)
            {
                case "中国移动": return "@cmcc";
                case "中国联通": return "@unicom";
                case "中国电信": return "@telecom";
                case "校园单宽": return "@other";
                case "校园网": return "@zzulis";
                default: return "@zzulis";
            }
        }

        public static string OperatorLabel(string suffix)
        {
            switch (suffix)
            {
                case "@cmcc": return "中国移动";
                case "@unicom": return "中国联通";
                case "@telecom": return "中国电信";
                case "@other": return "校园单宽";
                default: return "校园网";
            }
        }
    }

    public static class Paths
    {
        public static string AppDir
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZzuliAutoLogin");
                return dir;
            }
        }
        public static string ConfigPath { get { return Path.Combine(AppDir, "config.json"); } }
        public static string LogPath { get { return Path.Combine(AppDir, "auto-login.log"); } }
        public static string StatusPath { get { return Path.Combine(AppDir, "status.json"); } }
    }
}

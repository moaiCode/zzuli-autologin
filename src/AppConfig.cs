using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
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
        [ScriptIgnore]
        public string password = "";
        // DPAPI ciphertext is the only password representation written to disk.
        public string passwordProtected = "";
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

        // 版本更新设置（旧配置缺省时自动采用默认值）
        public bool autoCheckUpdates = true;    // 启动时自动检查更新
        public bool autoInstallUpdates = false; // 发现更新后自动下载并安装

        public int checkIntervalSec = 60;
        public int wifiRetryIntervalSec = 15;
        public int probeTimeoutMs = 6000;
        public int loginRetry = 3;
        public int loginRetryDelayMs = 4000;
        public int notifyCooldownSec = 120;
        public int nightRetryIntervalSec = 900;   // 夜间禁网时段的重试间隔（秒），默认 900 = 15 分钟
        public int[] reconnectBackoffSec = new int[] { 15, 30, 60, 120, 300 };
        public List<string> probeUrls = new List<string>(new string[] {"http://connect.rom.miui.com/generate_204", "http://detectportal.firefox.com/success.txt", "http://www.msftconnecttest.com/connecttest.txt"});

        private static readonly object saveLock = new object();
        internal static object SyncRoot { get { return saveLock; } }

        private static readonly byte[] CredentialEntropy = Encoding.UTF8.GetBytes("ZzuliAutoLogin.Config.v1");

        // Parse legacy clear-text files without letting the serializer persist the password again.
        internal static AppConfig DeserializeForDisk(string json, out bool legacy)
        {
            legacy = false;
            JavaScriptSerializer ser = new JavaScriptSerializer();
            Dictionary<string, object> fields = ser.Deserialize<Dictionary<string, object>>(json);
            if (fields == null || !fields.ContainsKey("portal")) throw new FormatException("Invalid configuration.");
            AppConfig c = ser.Deserialize<AppConfig>(json);
            if (c == null) throw new FormatException("Invalid configuration.");
            object value;
            if (!string.IsNullOrEmpty(c.passwordProtected))
            {
                byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(c.passwordProtected), CredentialEntropy, DataProtectionScope.CurrentUser);
                try { c.password = Encoding.UTF8.GetString(bytes); }
                finally { Array.Clear(bytes, 0, bytes.Length); }
                // Mixed old/new file still needs rewriting to remove the legacy key.
                legacy = fields.ContainsKey("password");
            }
            else if (fields.TryGetValue("password", out value))
            {
                c.password = value as string ?? "";
                legacy = true;
            }
            c.ApplyDefaults();
            return c;
        }

        internal string SerializeForDisk()
        {
            AppConfig safe = Clone();
            byte[] bytes = Encoding.UTF8.GetBytes(password ?? "");
            try
            {
                safe.passwordProtected = bytes.Length == 0 ? "" :
                    Convert.ToBase64String(ProtectedData.Protect(bytes, CredentialEntropy, DataProtectionScope.CurrentUser));
                safe.password = "";
                // ScriptIgnore on password plus explicit removal provide defense in depth.
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> fields = ser.Deserialize<Dictionary<string, object>>(ser.Serialize(safe));
                fields.Remove("password");
                return ser.Serialize(fields);
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        private static AppConfig ParseFile(string path, out bool legacy)
        {
            legacy = false;
            if (!File.Exists(path)) return null;
            return DeserializeForDisk(File.ReadAllText(path, Encoding.UTF8), out legacy);
        }

        internal static AppConfig LoadStrict()
        {
            lock (saveLock)
            {
                bool legacy;
                try { return ParseFile(Paths.ConfigPath, out legacy); }
                catch { return null; }
            }
        }

        internal static string PreserveUnreadable(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                string dest = path + ".unreadable";
                if (File.Exists(dest))
                {
                    string sig;
                    using (SHA256 sha = SHA256.Create())
                    using (FileStream fs = File.OpenRead(path))
                    {
                        byte[] hash = sha.ComputeHash(fs);
                        sig = BitConverter.ToString(hash).Replace("-", "").Substring(0, 12);
                    }
                    dest += "." + sig;
                    if (File.Exists(dest)) return dest;
                }
                File.Copy(path, dest, false);
                return dest;
            }
            catch { return ""; }
        }

        public static AppConfig Load()
        {
            // A missing main file is first use; never resurrect a deleted account from .bak.
            lock (saveLock)
            {
                if (!File.Exists(Paths.ConfigPath)) return new AppConfig();
                AppConfig c = null; bool migrate = false;
                try { c = ParseFile(Paths.ConfigPath, out migrate); }
                catch { }
                if (c == null)
                {
                    // Keep the unreadable/undecryptable original before any rewrite, so a fresh
                    // account entry cannot destroy the only copy of the old ciphertext.
                    string preserved = PreserveUnreadable(Paths.ConfigPath);
                    try { c = ParseFile(Paths.ConfigPath + ".bak", out migrate); }
                    catch { c = null; }
                    if (c == null)
                    {
                        PreserveUnreadable(Paths.ConfigPath + ".bak");
                        Logger.Log("config cannot be read or decrypted by this Windows user" +
                            (preserved.Length > 0 ? "; original preserved as " + Path.GetFileName(preserved) : ""));
                        return new AppConfig();
                    }
                    migrate = true;
                    Logger.Log("config restored from backup after primary file could not be read or decrypted" +
                        (preserved.Length > 0 ? "; original preserved as " + Path.GetFileName(preserved) : ""));
                }
                if (migrate)
                {
                    string err;
                    if (!c.TrySave(out err)) Logger.Log("config rewrite failed; check configuration permissions");
                }
                return c;
            }
        }

        public AppConfig Clone()
        {
            AppConfig c = new AppConfig();
            c.CopyFrom(this);
            return c;
        }

        private static void WriteAtomic(string path, string json)
        {
            string tmp = path + ".tmp";
            try
            {
                // Same directory/volume; never fall back to a partially visible File.Copy.
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null, true);
                else File.Move(tmp, path);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        public bool TrySave(out string error)
        {
            error = "";
            lock (saveLock)
            {
                try
                {
                    Directory.CreateDirectory(Paths.AppDir);
                    string json = SerializeForDisk();
                    // Create an encrypted previous-version backup before committing. A legacy
                    // plaintext backup is replaced rather than copied forward.
                    if (File.Exists(Paths.ConfigPath))
                    {
                        string backup = json;
                        try
                        {
                            bool legacy;
                            AppConfig previous = ParseFile(Paths.ConfigPath, out legacy);
                            if (previous != null) backup = previous.SerializeForDisk();
                        }
                        catch { }
                        WriteAtomic(Paths.ConfigPath + ".bak", backup);
                    }
                    else if (File.Exists(Paths.ConfigPath + ".bak"))
                        File.Delete(Paths.ConfigPath + ".bak");
                    WriteAtomic(Paths.ConfigPath, json);
                    return true;
                }
                catch (Exception ex)
                {
                    error = "无法安全写入配置：" + ex.GetType().Name;
                    return false;
                }
            }
        }

        public bool TryCommit(AppConfig draft, out string error)
        {
            lock (saveLock)
            {
                if (!draft.TrySave(out error)) return false;
                CopyFrom(draft);
                Logger.SetSecrets(username, password);
                return true;
            }
        }

        public bool TrySave() { string err; return TrySave(out err); }

        public void Save()
        {
            string err;
            TrySave(out err);
        }

        public void ApplyDefaults()
        {
            if (probeUrls == null || probeUrls.Count == 0)
                probeUrls = new List<string>(new string[] {"http://connect.rom.miui.com/generate_204", "http://detectportal.firefox.com/success.txt", "http://www.msftconnecttest.com/connecttest.txt"});
            if (reconnectBackoffSec == null || reconnectBackoffSec.Length == 0)
                reconnectBackoffSec = new int[] { 15, 30, 60, 120, 300 };
            if (netMode != "auto" && netMode != "wired" && netMode != "wireless") netMode = "auto";
            bool badBackoff = reconnectBackoffSec.Length > 10;
            foreach (int seconds in reconnectBackoffSec) if (seconds < 5 || seconds > 86400) badBackoff = true;
            if (badBackoff) reconnectBackoffSec = new int[] { 15, 30, 60, 120, 300 };
            if (theme != "light" && theme != "dark" && theme != "system") theme = "system";
            if (checkIntervalSec < 10) checkIntervalSec = 10;
            if (checkIntervalSec > 3600) checkIntervalSec = 3600;
            if (wifiRetryIntervalSec < 5) wifiRetryIntervalSec = 5;
            if (wifiRetryIntervalSec > 600) wifiRetryIntervalSec = 600;
            if (probeTimeoutMs < 1000) probeTimeoutMs = 1000;
            if (probeTimeoutMs > 30000) probeTimeoutMs = 30000;
            if (loginRetry < 1) loginRetry = 1;
            if (loginRetry > 10) loginRetry = 10;
            if (loginRetryDelayMs < 500) loginRetryDelayMs = 500;
            if (loginRetryDelayMs > 60000) loginRetryDelayMs = 60000;
            if (notifyCooldownSec < 0) notifyCooldownSec = 0;
            if (notifyCooldownSec > 86400) notifyCooldownSec = 86400;
            if (nightRetryIntervalSec <= 0) nightRetryIntervalSec = 900;
            if (nightRetryIntervalSec < 60) nightRetryIntervalSec = 60;
            if (nightRetryIntervalSec > 86400) nightRetryIntervalSec = 86400;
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

        // Copy every field in place (used by the config watcher so the UI and the daemon keep
        // sharing the very same AppConfig instance after an external config.json edit).
        public void CopyFrom(AppConfig o)
        {
            if (o == null || ReferenceEquals(o, this)) return;
            lock (saveLock)
            {
            ssid = o.ssid;
            portal = o.portal;
            portalApi = o.portalApi;
            portalWired = o.portalWired;
            portalWiredApi = o.portalWiredApi;
            username = o.username;
            password = o.password;
            passwordProtected = o.passwordProtected;
            accountSuffix = o.accountSuffix;
            netMode = o.netMode;
            autoStart = o.autoStart;
            notifyEnabled = o.notifyEnabled;
            keepAlive = o.keepAlive;
            theme = o.theme;
            notifyOnline = o.notifyOnline;
            notifyOffline = o.notifyOffline;
            notifyFail = o.notifyFail;
            notifyNight = o.notifyNight;
            notifyWifi = o.notifyWifi;
            notifySound = o.notifySound;
            autoCheckUpdates = o.autoCheckUpdates;
            autoInstallUpdates = o.autoInstallUpdates;
            checkIntervalSec = o.checkIntervalSec;
            wifiRetryIntervalSec = o.wifiRetryIntervalSec;
            probeTimeoutMs = o.probeTimeoutMs;
            loginRetry = o.loginRetry;
            loginRetryDelayMs = o.loginRetryDelayMs;
            notifyCooldownSec = o.notifyCooldownSec;
            nightRetryIntervalSec = o.nightRetryIntervalSec;
            reconnectBackoffSec = o.reconnectBackoffSec == null ? null : (int[])o.reconnectBackoffSec.Clone();
            probeUrls = o.probeUrls == null ? null : new List<string>(o.probeUrls);
            }
        }

        // 一键恢复高级设置里的调优参数（不影响账号、密码、SSID、主题、通知开关等个人设置）。
        public void ResetAdvancedDefaults()
        {
            checkIntervalSec = 60;
            wifiRetryIntervalSec = 15;
            probeTimeoutMs = 6000;
            loginRetry = 3;
            loginRetryDelayMs = 4000;
            // 通知冷却已在通知页单独管理，不属于高级调优参数的恢复范围
            nightRetryIntervalSec = 900;
            reconnectBackoffSec = new int[] { 15, 30, 60, 120, 300 };
            probeUrls = new List<string>(new string[] {
                "http://connect.rom.miui.com/generate_204",
                "http://detectportal.firefox.com/success.txt",
                "http://www.msftconnecttest.com/connecttest.txt" });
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
        public static string QuitMarkerPath { get { return Path.Combine(AppDir, "quit.flag"); } }
        public static string UpdateLockPath { get { return Path.Combine(AppDir, "update.lock"); } }
        public static string UpdateLogPath { get { return Path.Combine(AppDir, "update.log"); } }
        public static string UpdateResultPath { get { return Path.Combine(AppDir, "update-result.txt"); } }
        public static string UpdateJournalPath { get { return Path.Combine(AppDir, "update.journal"); } }
    }
}


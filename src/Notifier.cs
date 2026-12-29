using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ZzuliApp
{
    // 通知发送：托盘气泡在 Win10/11 上由系统通知中心以右下角横幅呈现。
    // 生产通知按 key 独立去重/冷却；测试通知走独立通道，不读写生产去重状态。
    public static class Notifier
    {
        private static readonly object gate = new object();
        private static readonly Dictionary<string, DateTime> lastTimes = new Dictionary<string, DateTime>();
        private static NotifyIcon tray;
        private static Control uiHost;

        public static void RegisterAppIdentity()
        {
            try
            {
                string key = @"Software\Classes\AppUserModelId\ZzuliAutoLogin";
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key))
                {
                    if (k != null)
                    {
                        k.SetValue("DisplayName", "校园网自动登录");
                        k.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
                    }
                }
            }
            catch { }
        }

        public static void SetTray(NotifyIcon icon, Control host)
        {
            tray = icon;
            uiHost = host;
        }

        public static void ClearTray(NotifyIcon icon)
        {
            if (icon == null || ReferenceEquals(icon, tray)) { tray = null; uiHost = null; }
        }

        public static bool Notify(string title, string body, string dedupeKey, int cooldownSec, bool enabled)
        {
            if (!enabled) return false;
            if (!string.IsNullOrEmpty(dedupeKey) && cooldownSec > 0)
            {
                lock (gate)
                {
                    DateTime last;
                    if (lastTimes.TryGetValue(dedupeKey, out last) && (DateTime.Now - last).TotalSeconds < cooldownSec)
                        return false;
                    lastTimes[dedupeKey] = DateTime.Now;
                }
            }
            else if (!string.IsNullOrEmpty(dedupeKey))
            {
                lock (gate) { lastTimes[dedupeKey] = DateTime.Now; }
            }
            string stampedBody = Stamp(body);
            if (TryBalloon(title, stampedBody)) return true;
            return TryToast(title, stampedBody);
        }

        // 测试通知：不检查/不写入生产通知的冷却与去重记录。
        public static bool NotifyTest(string title, string body)
        {
            string stampedBody = Stamp(body);
            if (TryBalloon(title, stampedBody)) return true;
            return TryToast(title, stampedBody);
        }

        private static string Stamp(string body)
        {
            return (body ?? "") + "\r\n时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        }

        private static bool TryBalloon(string title, string body)
        {
            NotifyIcon t = tray;
            if (t == null) return false;
            try
            {
                Control host = uiHost;
                if (host != null && host.IsHandleCreated && !host.IsDisposed)
                {
                    if (host.InvokeRequired)
                    {
                        host.BeginInvoke((MethodInvoker)delegate { ShowBalloon(t, title, body); });
                        return true;
                    }
                }
                ShowBalloon(t, title, body);
                return true;
            }
            catch { return false; }
        }

        private static void ShowBalloon(NotifyIcon t, string title, string body)
        {
            try
            {
                t.BalloonTipIcon = ToolTipIcon.Info;
                t.BalloonTipTitle = title ?? "";
                t.BalloonTipText = body ?? "";
                t.ShowBalloonTip(6000);
            }
            catch (Exception ex) { try { Logger.Log("notify balloon failed: " + ex.Message); } catch { } }
        }

        private static bool TryToast(string title, string body)
        {
            try
            {
                Type toastType = Type.GetType("Windows.UI.Notifications.ToastNotification, Windows.UI.Notifications, ContentType=WindowsRuntime");
                Type managerType = Type.GetType("Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType=WindowsRuntime");
                Type xmlDocType = Type.GetType("Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType=WindowsRuntime");
                if (toastType == null || managerType == null || xmlDocType == null)
                {
                    try { Logger.Log("notify toast unavailable: " + (toastType == null ? "toast " : "") + (managerType == null ? "manager " : "") + (xmlDocType == null ? "xml " : "")); } catch { }
                    return false;
                }

                string xml = "<toast><visual><binding template=\"ToastGeneric\">" +
                    "<text>" + Escape(title) + "</text><text>" + Escape(body) + "</text>" +
                    "</binding></visual></toast>";

                object xmlDoc = Activator.CreateInstance(xmlDocType);
                MethodInfo loadXml = xmlDocType.GetMethod("LoadXml", new Type[] { typeof(string) });
                loadXml.Invoke(xmlDoc, new object[] { xml });

                object notifier = managerType.GetMethod("CreateToastNotifier", new Type[] { typeof(string) }).Invoke(null, new object[] { "ZzuliAutoLogin" });
                object toast = Activator.CreateInstance(toastType, new object[] { xmlDoc });
                MethodInfo show = notifier.GetType().GetMethod("Show");
                show.Invoke(notifier, new object[] { toast });
                return true;
            }
            catch (Exception ex) { try { Logger.Log("notify toast failed: " + ex.Message); } catch { } return false; }
        }

        private static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
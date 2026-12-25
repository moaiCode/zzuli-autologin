using System;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ZzuliApp
{
    // 通知发送。
    // 首选「托盘图标气泡通知」(NotifyIcon.ShowBalloonTip)：在 Win10/11 上它由系统通知中心以右下角横幅呈现，
    // 免安装单 exe 无需 Start Menu 快捷方式或额外的 AUMID 注册即可送达（已实测）。
    // 早先直接调用 WinRT ToastNotification + 自定义 AUMID 的方式在本机被系统静默丢弃（通知未入通知中心），
    // 只作为托盘尚未准备好时的兜底保留。
    public static class Notifier
    {
        private static string lastKey = "";
        private static DateTime lastTime = DateTime.MinValue;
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

        // 由主窗体在创建托盘图标后调用，之后所有通知都通过这个托盘图标弹出。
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
            if (!string.IsNullOrEmpty(dedupeKey))
            {
                if (dedupeKey == lastKey && (DateTime.Now - lastTime).TotalSeconds < cooldownSec) return false;
                lastKey = dedupeKey;
                lastTime = DateTime.Now;
            }
            if (TryBalloon(title, body)) return true;
            return TryToast(title, body);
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
                    // 可能在守护线程里被调用：切回 UI 线程再弹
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
                t.BalloonTipTitle = title ?? "";
                t.BalloonTipText = body ?? "";
                t.ShowBalloonTip(6000);
            }
            catch { }
        }

        private static bool TryToast(string title, string body)
        {
            try
            {
                Type toastType = Type.GetType("Windows.UI.Notifications.ToastNotification, Windows.UI.Notifications, ContentType=WindowsRuntime");
                Type managerType = Type.GetType("Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType=WindowsRuntime");
                Type xmlDocType = Type.GetType("Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType=WindowsRuntime");
                if (toastType == null || managerType == null || xmlDocType == null) return false;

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
            catch { return false; }
        }

        private static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
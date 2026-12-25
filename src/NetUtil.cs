using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ZzuliApp
{
    // Network adapter discovery: separate wireless (WLAN) and wired (Ethernet), exclude virtual/loopback/BT.
    // Uses NetworkInterface (no WMI dependency).
    public class NetAdapter
    {
        public string Name;          // InterfaceAlias
        public string Description;
        public bool IsWireless;
        public bool Up;
        public string IPv4;
    }

    public static class NetUtil
    {
        public static List<NetAdapter> ListAdapters()
        {
            List<NetAdapter> result = new List<NetAdapter>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    string desc = ni.Description ?? "";
                    string low = desc.ToLower();
                    // exclude loopback / pseudo / virtual switch / vpn / bluetooth / wi-fi direct virtual
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (low.Contains("bluetooth")) continue;
                    if (low.Contains("wi-fi direct") || low.Contains("wifi direct")) continue;
                    if (low.Contains("hyper-v") || low.Contains("default switch") || low.Contains("virtual")) continue;
                    if (low.Contains("vpn") || low.Contains("pseudo")) continue;

                    bool isWireless = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                        || low.Contains("wireless") || low.Contains("wi-fi") || low.Contains("wlan") || low.Contains("802.11");

                    NetAdapter a = new NetAdapter();
                    a.Name = ni.Name;
                    a.Description = desc;
                    a.IsWireless = isWireless;
                    a.Up = ni.OperationalStatus == OperationalStatus.Up;
                    a.IPv4 = a.Up ? FindIpv4(ni) : "";
                    result.Add(a);
                }
            }
            catch { }
            return result;
        }

        public static string FindIpv4(NetworkInterface ni)
        {
            foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    string s = ip.Address.ToString();
                    if (!s.StartsWith("169.254.")) return s;
                }
            }
            return "";
        }

        public static string FindIpv4(string alias)
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (string.Equals(ni.Name, alias, StringComparison.OrdinalIgnoreCase)) return FindIpv4(ni);
            }
            return "";
        }

        // 是否有"已连接且拿到 IPv4"的有线网卡（供首次引导页判断有效链路）
        public static bool HasWiredUp()
        {
            foreach (NetAdapter a in ListAdapters())
            {
                if (!a.IsWireless && a.Up && !string.IsNullOrEmpty(a.IPv4)) return true;
            }
            return false;
        }

        public static string GetMac(string alias)
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!string.Equals(ni.Name, alias, StringComparison.OrdinalIgnoreCase)) continue;
                    byte[] bytes = ni.GetPhysicalAddress().GetAddressBytes();
                    if (bytes == null || bytes.Length == 0) return "";
                    string s = "";
                    for (int i = 0; i < bytes.Length; i++) s += bytes[i].ToString("X2");
                    return s;
                }
            }
            catch { }
            return "";
        }

        public static string GetGateway(string alias)
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!string.Equals(ni.Name, alias, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (GatewayIPAddressInformation gw in ni.GetIPProperties().GatewayAddresses)
                    {
                        if (gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork)
                            return gw.Address.ToString();
                    }
                }
            }
            catch { }
            return "";
        }

        public static string GetActiveAlias(bool wired)
        {
            List<NetAdapter> list = ListAdapters();
            NetAdapter best = list.FirstOrDefault(a => a.IsWireless != wired && a.Up && !string.IsNullOrEmpty(a.IPv4));
            if (best != null) return best.Name;
            NetAdapter any = list.FirstOrDefault(a => a.IsWireless != wired);
            return any != null ? any.Name : "";
        }

        // 当前 WLAN 关联的 SSID（netsh，GBK 输出）。失败返回空串。
        public static string GetWifiSsid()
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo("netsh", "wlan show interfaces");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
                try { psi.StandardOutputEncoding = System.Text.Encoding.GetEncoding(936); } catch { }
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(3000);
                    foreach (string raw in o.Split('\n'))
                    {
                        string t = raw.Trim();
                        if (t.StartsWith("SSID") && !t.StartsWith("BSSID"))
                        {
                            int c = t.IndexOf(':');
                            if (c > 0) return t.Substring(c + 1).Trim();
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        // Pick the active adapter per mode. Returns null when none matches.
        public static NetAdapter PickAdapter(string netMode)
        {
            List<NetAdapter> list = ListAdapters();
            IEnumerable<NetAdapter> pool;
            if (netMode == "wireless") pool = list.Where(a => a.IsWireless);
            else if (netMode == "wired") pool = list.Where(a => !a.IsWireless);
            else pool = list; // auto

            List<NetAdapter> up = pool.Where(a => a.Up && !string.IsNullOrEmpty(a.IPv4)).ToList();
            if (up.Count > 0)
            {
                if (netMode == "auto")
                {
                    // prefer wired (stable) when both are up; wireless as fallback
                    NetAdapter wired = up.FirstOrDefault(a => !a.IsWireless);
                    if (wired != null) return wired;
                    return up[0];
                }
                return up[0];
            }
            // no up adapter with an IPv4 yet:
            // auto mode prefers a wireless candidate so the daemon can try to join the saved
            // WiFi profile (a cable cannot be connected by software, WiFi can; if the cable
            // was just plugged in and is still doing DHCP, the next cycle picks it up).
            if (netMode == "auto")
            {
                NetAdapter wl = pool.FirstOrDefault(a => a.IsWireless);
                if (wl != null) return wl;
            }
            List<NetAdapter> any = pool.ToList();
            return any.Count > 0 ? any[0] : null;
        }
    }
}

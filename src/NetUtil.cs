using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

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
                    // exclude loopback / pseudo / virtual switch / vpn / tunnel / proxy TUN / bluetooth / wi-fi direct
                    if (IsIgnoredAdapter(desc, ni.NetworkInterfaceType)) continue;
                    string low = desc.ToLowerInvariant();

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

        public static bool IsIgnoredAdapter(string description, NetworkInterfaceType type)
        {
            if (type == NetworkInterfaceType.Loopback || type == NetworkInterfaceType.Tunnel) return true;
            string low = (description ?? "").ToLowerInvariant();
            if (low.Contains("bluetooth")) return true;
            if (low.Contains("wi-fi direct") || low.Contains("wifi direct")) return true;
            if (low.Contains("hyper-v") || low.Contains("default switch") || low.Contains("virtual")) return true;
            if (low.Contains("vpn") || low.Contains("pseudo")) return true;
            // Proxy TUN adapters (Clash/Mihomo Meta, WireGuard, Tailscale, ZeroTier, OpenVPN TAP, etc.)
            // are Up with a CGNAT/benchmark IPv4 (e.g. 198.18.0.1), but the campus portal rejects
            // login requests whose wlan_user_ip/source IP is not this machine's physical campus IP.
            if (low.Contains("tunnel") || low.Contains("wintun") || low.Contains("wireguard")) return true;
            if (low.Contains("tailscale") || low.Contains("zerotier") || low.Contains("clash") || low.Contains("mihomo")) return true;
            if (low.Contains("sing-box") || low.Contains("v2ray") || low.Contains("tap-win") || low.Contains("tap adapter")) return true;
            return false;
        }

        internal static bool IsUsableIPv4(IPAddress addr)
        {
            if (addr == null || addr.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = addr.GetAddressBytes();
            if (b[0] == 0 || b[0] == 127) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;
            return true;
        }

        public static string FindIpv4(NetworkInterface ni)
        {
            foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    if (IsUsableIPv4(ip.Address)) return ip.Address.ToString();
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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WlanInterfaceInfo
        {
            public Guid Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
            public int State;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct WlanSsid
        {
            public uint Length;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Bytes;
        }
        // Prefix of WLAN_CONNECTION_ATTRIBUTES through the association SSID.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WlanConnectionPrefix
        {
            public int State;
            public int Mode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
            public WlanSsid Ssid;
        }
        [DllImport("wlanapi.dll")]
        private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);
        [DllImport("wlanapi.dll")]
        private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")]
        private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")]
        private static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr reserved, out uint dataSize, out IntPtr data, out int valueType);
        [DllImport("wlanapi.dll")]
        private static extern void WlanFreeMemory(IntPtr memory);

        public static string GetWifiSsid() { return GetWifiSsid(""); }

        // Current association, not the configured target SSID. If Windows denies WLAN
        // access, return unknown; never invent the currently connected network name.
        public static string GetWifiSsid(string alias)
        {
            IntPtr handle = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                Guid target = Guid.Empty;
                if (!string.IsNullOrEmpty(alias))
                    foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                        if (ni.Name == alias) { Guid.TryParse(ni.Id, out target); break; }
                uint negotiated;
                if (WlanOpenHandle(2, IntPtr.Zero, out negotiated, out handle) != 0) return "";
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0 || list == IntPtr.Zero) return "";
                int count = Marshal.ReadInt32(list);
                int stride = Marshal.SizeOf(typeof(WlanInterfaceInfo));
                for (int i = 0; i < count && i < 128; i++)
                {
                    WlanInterfaceInfo info = (WlanInterfaceInfo)Marshal.PtrToStructure(IntPtr.Add(list, 8 + i * stride), typeof(WlanInterfaceInfo));
                    if (info.State != 1 || (target != Guid.Empty && info.Id != target)) continue;
                    IntPtr data = IntPtr.Zero;
                    try
                    {
                        uint size; int kind; Guid id = info.Id;
                        if (WlanQueryInterface(handle, ref id, 7, IntPtr.Zero, out size, out data, out kind) != 0 || data == IntPtr.Zero) continue;
                        if (size < (uint)Marshal.SizeOf(typeof(WlanConnectionPrefix))) continue;
                        WlanConnectionPrefix c = (WlanConnectionPrefix)Marshal.PtrToStructure(data, typeof(WlanConnectionPrefix));
                        int len = (int)Math.Min(c.Ssid.Length, (uint)32);
                        if (len > 0 && c.Ssid.Bytes != null) return Encoding.UTF8.GetString(c.Ssid.Bytes, 0, len);
                    }
                    finally { if (data != IntPtr.Zero) WlanFreeMemory(data); }
                }
            }
            catch { }
            finally
            {
                try { if (list != IntPtr.Zero) WlanFreeMemory(list); } catch { }
                try { if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero); } catch { }
            }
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

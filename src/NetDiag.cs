using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ZzuliApp
{
    public class DiagRow
    {
        public string Name = "";
        public string Desc = "";
        public int State = 0;      // 0 等待 / 1 测试中 / 2 完成
        public string Result = "";
        public bool Info = false;  // 仅作参考的中性结果（不判为异常，也不代表失败）
        public int Level = 0;      // 0 中性/未知, 1 正常, 2 警告, 3 异常
    }

    // 网络诊断：逐项实测（网关 / 门户 / 会话 / DNS / 外网 / 丢包抖动 / 上下行测速）
    public static class NetDiag
    {
        public static List<DiagRow> CreateRows(bool wired)
        {
            List<DiagRow> rows = new List<DiagRow>();
            rows.Add(Row("本机网关", "内网链路是否畅通（Ping 默认网关）"));
            rows.Add(Row("认证门户连通", "门户服务器响应延迟（" + (wired ? "10.30.1.19" : "10.168.6.10") + "）"));
            rows.Add(Row("门户会话状态", "门户侧的会话查询结果；部分无线门户登录后不回报，以外网连通为准"));
            rows.Add(Row("DNS 解析", "解析 www.baidu.com 的耗时"));
            rows.Add(Row("外网连通性", "检查能否真正访问互联网（排除门户劫持）"));
            rows.Add(Row("丢包与抖动", "向 223.5.5.5 发送 10 个探测包"));
            rows.Add(Row("下载速度", "短时下载测速，结果为估算值"));
            rows.Add(Row("上传速度", "短时上传测速，结果为估算值"));
            return rows;
        }

        private static DiagRow Row(string name, string desc)
        {
            DiagRow r = new DiagRow();
            r.Name = name; r.Desc = desc;
            return r;
        }

        private static bool Cancelled(Func<bool> f)
        {
            try { return f != null && f(); } catch { return false; }
        }

        private static void Mark(List<DiagRow> rows, int i, int state, string result, int level, Action refresh, bool info)
        {
            try
            {
                lock (rows)
                {
                    rows[i].State = state;
                    if (result != null) rows[i].Result = result;
                    rows[i].Level = level;
                    rows[i].Info = info;
                }
            }
            catch { }
            if (refresh != null) refresh();
        }

        internal static List<DiagRow> Snapshot(List<DiagRow> rows)
        {
            List<DiagRow> copy = new List<DiagRow>();
            if (rows == null) return copy;
            lock (rows)
                foreach (DiagRow item in rows)
                    copy.Add(new DiagRow { Name = item.Name, Desc = item.Desc, State = item.State, Result = item.Result, Info = item.Info, Level = item.Level });
            return copy;
        }

        // Conservative heuristic for the measured HTTP request, not a claim about all latency.
        internal static int ExternalResponseLevel(int milliseconds)
        {
            return milliseconds < 0 ? 3 : (milliseconds >= 1000 ? 2 : 1);
        }

        public static void Run(AppConfig cfg, bool wired, string alias, List<DiagRow> rows, Action refresh, Action<int> progress, Func<bool> isCancelled, Action<string> done)
        {
            string summary = "done";
            bool cancelled = false;
            try
            {
                PortalSite site = PortalClient.SiteFor(cfg, wired);
                string gw = string.IsNullOrEmpty(alias) ? "" : NetUtil.GetGateway(alias);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 0 网关
                Mark(rows, 0, 1, null, 0, refresh, false);
                int gwMs = string.IsNullOrEmpty(gw) ? -1 : PingMs(gw, 1500);
                if (string.IsNullOrEmpty(gw)) Mark(rows, 0, 2, "未获取到默认网关", 3, refresh, false);
                else if (gwMs >= 0) Mark(rows, 0, 2, gw + " · " + gwMs + " ms", 1, refresh, false);
                else Mark(rows, 0, 2, gw + " · 超时", 3, refresh, false);
                if (progress != null) progress(12);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 1 门户
                Mark(rows, 1, 1, null, 0, refresh, false);
                string portalHost = HostOf(site.Portal);
                int pMs = PingMs(portalHost, 1500);
                if (pMs < 0) pMs = HttpMs(site.Portal, 3000);
                if (pMs >= 0) Mark(rows, 1, 2, portalHost + " · " + pMs + " ms", 1, refresh, false);
                else Mark(rows, 1, 2, portalHost + " · 不可达", 3, refresh, false);
                if (progress != null) progress(24);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 2 会话（先查，等外网连通性测完再落定结论）
                Mark(rows, 2, 1, null, 0, refresh, false);
                bool sess = false;
                try { sess = PortalClient.IsSessionOnline(cfg, site); } catch { }
                if (progress != null) progress(36);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 3 DNS
                Mark(rows, 3, 1, null, 0, refresh, false);
                string dnsTxt = "解析失败";
                int dnsLevel = 3;
                try
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    IPAddress[] addrs = Dns.GetHostAddresses("www.baidu.com");
                    sw.Stop();
                    string ip = "";
                    foreach (IPAddress a in addrs) { if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a.ToString(); break; } }
                    if (ip.Length == 0 && addrs.Length > 0) ip = addrs[0].ToString();
                    if (addrs.Length > 0) { dnsTxt = ip + " · " + sw.ElapsedMilliseconds + " ms"; dnsLevel = 1; }
                }
                catch { }
                Mark(rows, 3, 2, dnsTxt, dnsLevel, refresh, false);
                if (progress != null) progress(48);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 4 外网连通
                Mark(rows, 4, 1, null, 0, refresh, false);
                string extTxt = "不可达（可能被门户劫持）";
                bool extOk = false; int extMs = -1;
                try
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    ProbeResult p1 = PortalClient.Probe("http://www.baidu.com", 4000);
                    sw.Stop();
                    if (p1 != null && p1.Ok && !p1.PortalHijack) { extOk = true; extMs = (int)sw.ElapsedMilliseconds; }
                    if (!extOk)
                    {
                        Stopwatch sw2 = Stopwatch.StartNew();
                        ProbeResult p2 = PortalClient.Probe("http://www.msftconnecttest.com/connecttest.txt", 4000);
                        sw2.Stop();
                        if (p2 != null && p2.Ok && !p2.PortalHijack) { extOk = true; extMs = (int)sw2.ElapsedMilliseconds; }
                    }
                }
                catch { }
                if (extOk) { extTxt = "可达 · " + extMs + " ms"; Mark(rows, 4, 2, extTxt, ExternalResponseLevel(extMs), refresh, false); }
                else Mark(rows, 4, 2, extTxt, 3, refresh, false);

                // 落定第 2 项「门户会话状态」
                if (sess)
                {
                    Mark(rows, 2, 2, "已在线", 1, refresh, false);
                }
                else if (extOk)
                {
                    Mark(rows, 2, 2, "未回报，以外网连通为准", 0, refresh, true);
                }
                else
                {
                    Mark(rows, 2, 2, "未认证", 3, refresh, false);
                }
                if (progress != null) progress(60);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 5 丢包 / 抖动
                Mark(rows, 5, 1, null, 0, refresh, false);
                int sent = 10, recv = 0; double jitter = 0; int last = -1;
                for (int k = 0; k < sent; k++)
                {
                    if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                    int ms = PingMs("223.5.5.5", 1000);
                    if (ms >= 0)
                    {
                        recv++;
                        if (last >= 0) jitter += Math.Abs(ms - last);
                        last = ms;
                    }
                }
                int loss = (int)Math.Round((sent - recv) * 100.0 / sent);
                if (recv > 1) jitter = jitter / (recv - 1);
                int lossLevel = recv == 0 ? 3 : (loss >= 20 ? 3 : (loss > 0 ? 2 : 1));
                Mark(rows, 5, 2, loss + "% 丢包 · 抖动 " + ((int)Math.Round(jitter)) + " ms", lossLevel, refresh, false);
                if (progress != null) progress(72);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 6 下载
                Mark(rows, 6, 1, null, 0, refresh, false);
                string dl = DownloadTest(isCancelled);
                if (dl == null) { cancelled = true; goto finish; }
                int dlLevel = dl.StartsWith("不可用") ? 2 : (SpeedMbps(dl) >= 1.0 ? 1 : 2);
                Mark(rows, 6, 2, dl, dlLevel, refresh, false);
                if (progress != null) progress(88);

                if (Cancelled(isCancelled)) { cancelled = true; goto finish; }
                // 7 上传
                Mark(rows, 7, 1, null, 0, refresh, false);
                string ul = UploadTest(isCancelled);
                if (ul == null) { cancelled = true; goto finish; }
                int ulLevel = ul.StartsWith("不可用") ? 2 : (SpeedMbps(ul) >= 0.5 ? 1 : 2);
                Mark(rows, 7, 2, ul, ulLevel, refresh, false);
                if (progress != null) progress(100);
            }
            catch (Exception ex)
            {
                summary = "err:" + ex.GetType().Name;
            }
            goto finish;

        finish:
            if (cancelled)
            {
                try
                {
                    lock (rows)
                        for (int i = 0; i < rows.Count; i++)
                        {
                            if (rows[i].State == 1) { rows[i].State = 2; rows[i].Result = "已取消"; rows[i].Level = 0; }
                        }
                }
                catch { }
                summary = "cancelled";
                if (refresh != null) refresh();
            }
            if (done != null) done(summary);
        }

        private static double SpeedMbps(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return -1;
                int sp = text.IndexOf(' ');
                string head = sp > 0 ? text.Substring(0, sp) : text;
                double v;
                if (double.TryParse(head, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            }
            catch { }
            return -1;
        }

        private static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return url; }
        }

        public static int PingMs(string host, int timeoutMs)
        {
            try
            {
                using (Ping p = new Ping())
                {
                    PingReply r = p.Send(host, timeoutMs);
                    if (r != null && r.Status == IPStatus.Success) return (int)r.RoundtripTime;
                    return -1;
                }
            }
            catch { return -1; }
        }

        private static int HttpMs(string url, int timeoutMs)
        {
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;
                req.KeepAlive = false;
                req.AllowAutoRedirect = false;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    sw.Stop();
                    return (int)sw.ElapsedMilliseconds;
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    try { wex.Response.Close(); } catch { }
                    return 1;
                }
                return -1;
            }
            catch { return -1; }
        }

        private static string DownloadTest(Func<bool> isCancelled)
        {
            string[] urls = new string[] {
                "https://speed.cloudflare.com/__down?bytes=3145728",
                "http://speedtest.tele2.net/10MB.zip"
            };
            foreach (string url in urls)
            {
                if (Cancelled(isCancelled)) return null;
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.Timeout = 8000;
                    req.ReadWriteTimeout = 10000;
                    req.Proxy = null;
                    req.KeepAlive = false;
                    req.UserAgent = "ZzuliAutoLogin/2.3";
                    Stopwatch sw = Stopwatch.StartNew();
                    long total = 0;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    {
                        byte[] buf = new byte[32768];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            if (Cancelled(isCancelled)) return null;
                            total += n;
                            if (sw.ElapsedMilliseconds > 9000) break;
                        }
                    }
                    sw.Stop();
                    if (total < 100 * 1024) continue;
                    double sec = Math.Max(0.05, sw.ElapsedMilliseconds / 1000.0);
                    double mbps = total * 8.0 / 1000000.0 / sec;
                    return mbps.ToString("0.0") + " Mbps · 约 " + (mbps / 8.0).ToString("0.0") + " MB/s";
                }
                catch { }
            }
            return "不可用（测速源无法访问）";
        }

        private static string UploadTest(Func<bool> isCancelled)
        {
            byte[] data = new byte[1024 * 1024];
            try
            {
                if (Cancelled(isCancelled)) return null;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__up");
                req.Method = "POST";
                req.Timeout = 12000;
                req.ReadWriteTimeout = 12000;
                req.ContentType = "application/octet-stream";
                req.ContentLength = data.Length;
                req.Proxy = null;
                req.KeepAlive = false;
                req.UserAgent = "ZzuliAutoLogin/2.3";
                Stopwatch sw = Stopwatch.StartNew();
                using (Stream rs = req.GetRequestStream())
                {
                    int off = 0;
                    while (off < data.Length)
                    {
                        if (Cancelled(isCancelled)) return null;
                        int chunk = Math.Min(65536, data.Length - off);
                        rs.Write(data, off, chunk);
                        off += chunk;
                    }
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    sw.Stop();
                }
                double sec = Math.Max(0.05, sw.ElapsedMilliseconds / 1000.0);
                double mbps = data.Length * 8.0 / 1000000.0 / sec;
                return mbps.ToString("0.0") + " Mbps · 约 " + (mbps / 8.0).ToString("0.0") + " MB/s";
            }
            catch
            {
                if (Cancelled(isCancelled)) return null;
                return "不可用（测速源无法访问）";
            }
        }
    }
}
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
            rows.Add(Row("下载速度", "从测速源下载约 3 MB 估算带宽"));
            rows.Add(Row("上传速度", "向测速源上传 1 MB 估算带宽"));
            return rows;
        }

        private static DiagRow Row(string name, string desc)
        {
            DiagRow r = new DiagRow();
            r.Name = name; r.Desc = desc;
            return r;
        }

        private static void Mark(List<DiagRow> rows, int i, int state, string result, Action refresh)
        {
            try
            {
                rows[i].State = state;
                if (result != null) rows[i].Result = result;
            }
            catch { }
            if (refresh != null) refresh();
        }

        public static void Run(AppConfig cfg, bool wired, string alias, List<DiagRow> rows, Action refresh, Action<int> progress, Action<string> done)
        {
            string summary = "";
            try
            {
                PortalSite site = PortalClient.SiteFor(cfg, wired);
                string gw = string.IsNullOrEmpty(alias) ? "" : NetUtil.GetGateway(alias);

                // 0 网关
                Mark(rows, 0, 1, null, refresh);
                int gwMs = string.IsNullOrEmpty(gw) ? -1 : PingMs(gw, 1500);
                if (string.IsNullOrEmpty(gw)) Mark(rows, 0, 2, "未获取到默认网关", refresh);
                else if (gwMs >= 0) Mark(rows, 0, 2, gw + " · " + gwMs + " ms", refresh);
                else Mark(rows, 0, 2, gw + " · 超时", refresh);
                if (progress != null) progress(12);

                // 1 门户
                Mark(rows, 1, 1, null, refresh);
                string portalHost = HostOf(site.Portal);
                int pMs = PingMs(portalHost, 1500);
                if (pMs < 0) pMs = HttpMs(site.Portal, 3000);
                if (pMs >= 0) Mark(rows, 1, 2, portalHost + " · " + pMs + " ms", refresh);
                else Mark(rows, 1, 2, portalHost + " · 不可达", refresh);
                if (progress != null) progress(24);

                // 2 会话（先查，但等第 4 项外网连通性测完再落定结论）
                // 实测：无线门户 10.168.6.10 在已认证且外网正常时 chkstatus 仍会返回 result=0，
                // 所以 result=0 不能直接判成「未认证」，必须结合外网是否真正可达。
                Mark(rows, 2, 1, null, refresh);
                bool sess = false;
                try { sess = PortalClient.IsSessionOnline(cfg, site); } catch { }
                if (progress != null) progress(36);

                // 3 DNS
                Mark(rows, 3, 1, null, refresh);
                string dnsTxt = "解析失败";
                try
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    IPAddress[] addrs = Dns.GetHostAddresses("www.baidu.com");
                    sw.Stop();
                    string ip = "";
                    foreach (IPAddress a in addrs) { if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a.ToString(); break; } }
                    if (ip.Length == 0 && addrs.Length > 0) ip = addrs[0].ToString();
                    if (addrs.Length > 0) dnsTxt = ip + " · " + sw.ElapsedMilliseconds + " ms";
                }
                catch { }
                Mark(rows, 3, 2, dnsTxt, refresh);
                if (progress != null) progress(48);

                // 4 外网连通
                Mark(rows, 4, 1, null, refresh);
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
                if (extOk) extTxt = "可达 · " + extMs + " ms";
                Mark(rows, 4, 2, extTxt, refresh);

                // 现在落定第 2 项「门户会话状态」
                if (sess)
                {
                    Mark(rows, 2, 2, "已在线（result=1）", refresh);
                }
                else if (extOk)
                {
                    // 门户没回报会话，但外网实测已通：属于门户侧误报，标为中性提示而不是故障
                    rows[2].Info = true;
                    Mark(rows, 2, 2, "未回报（result=0）", refresh);
                }
                else
                {
                    Mark(rows, 2, 2, "未认证（result=0）", refresh);
                }
                if (progress != null) progress(60);

                // 5 丢包 / 抖动
                Mark(rows, 5, 1, null, refresh);
                int sent = 10, recv = 0; double jitter = 0; int last = -1;
                for (int k = 0; k < sent; k++)
                {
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
                Mark(rows, 5, 2, loss + "% 丢包 · 抖动 " + ((int)Math.Round(jitter)) + " ms", refresh);
                if (progress != null) progress(72);

                // 6 下载
                Mark(rows, 6, 1, null, refresh);
                string dl = DownloadTest();
                Mark(rows, 6, 2, dl, refresh);
                if (progress != null) progress(88);

                // 7 上传
                Mark(rows, 7, 1, null, refresh);
                string ul = UploadTest();
                Mark(rows, 7, 2, ul, refresh);
                if (progress != null) progress(100);

                summary = "完成";
            }
            catch (Exception ex)
            {
                summary = "err:" + ex.Message;
            }
            if (done != null) done(summary);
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

        private static string DownloadTest()
        {
            string[] urls = new string[] {
                "https://speed.cloudflare.com/__down?bytes=3145728",
                "http://speedtest.tele2.net/10MB.zip"
            };
            foreach (string url in urls)
            {
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.Timeout = 8000;
                    req.ReadWriteTimeout = 10000;
                    req.Proxy = null;
                    req.KeepAlive = false;
                    req.UserAgent = "ZzuliAutoLogin/2.1";
                    Stopwatch sw = Stopwatch.StartNew();
                    long total = 0;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    {
                        byte[] buf = new byte[32768];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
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

        private static string UploadTest()
        {
            byte[] data = new byte[1024 * 1024];
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__up");
                req.Method = "POST";
                req.Timeout = 12000;
                req.ReadWriteTimeout = 12000;
                req.ContentType = "application/octet-stream";
                req.ContentLength = data.Length;
                req.Proxy = null;
                req.KeepAlive = false;
                req.UserAgent = "ZzuliAutoLogin/2.1";
                Stopwatch sw = Stopwatch.StartNew();
                using (Stream rs = req.GetRequestStream())
                {
                    rs.Write(data, 0, data.Length);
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
                return "不可用（测速源无法访问）";
            }
        }
    }
}
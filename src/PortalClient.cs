using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Threading;
using System.Web;

namespace ZzuliApp
{
    public class ProbeResult { public bool Ok; public int Code; public string FinalHost; public bool PortalHijack; public string Body; }

    public class PortalContext
    {
        public string Ip = "";
        public string Mac = "";
        public string Vlan = "0";
        public string ProgramIndex = "";
        public string PageIndex = "";
        public string LoginMethod = "20";
        public bool AccountPrefix = false;
        public string RegisterMode = "1";
        public string AcLogout = "0";
    }

    public class LoginResult { public bool Ok; public string Msg; public string Raw; }
    public class LogoutResult { public bool Ok; public string Msg; public string Raw; }

    // Per-link portal selection: wireless uses 10.168.6.10, wired uses 10.30.1.19.
    public class PortalSite
    {
        public string Portal = "";
        public string Api = "";
    }

    public static class PortalClient
    {
        private static System.Net.CookieContainer jar = new System.Net.CookieContainer();
        private static JavaScriptSerializer json = new JavaScriptSerializer();

        // Optional source-IP binding. Empty in normal use; diagnostic tools set it to test
        // the wireless portal while the wired link is still up (so the box stays online).
        public static string BindLocalIp = "";

        private static void ApplyBind(System.Net.HttpWebRequest req)
        {
            ApplyBind(req, null);
        }

        private static void ApplyBind(System.Net.HttpWebRequest req, string bindIp)
        {
            string bip = string.IsNullOrEmpty(bindIp) ? BindLocalIp : bindIp;
            if (string.IsNullOrEmpty(bip)) return;
            try
            {
                System.Net.IPAddress addr = System.Net.IPAddress.Parse(bip);
                req.ServicePoint.BindIPEndPointDelegate = delegate(System.Net.ServicePoint sp, System.Net.IPEndPoint remote, int retries)
                {
                    return new System.Net.IPEndPoint(addr, 0);
                };
            }
            catch { }
        }

        // Probe a URL. Detect captive-portal hijack: a redirect to the portal host or a
        // login page does NOT mean real internet. Returns false when hijacked.
        public static ProbeResult Probe(string url, int timeoutMs)
        {
            try
            {
                System.Net.HttpWebRequest req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                ApplyBind(req);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;
                req.Accept = "*/*";
                req.KeepAlive = false;
                req.UserAgent = "Mozilla/5.0 (ZzuliAutoLogin)";
                System.Net.WebResponse resp = req.GetResponse();
                string host = resp.ResponseUri == null ? "" : resp.ResponseUri.Host;
                string body = "";
                try { using (var sr = new System.IO.StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8)) body = sr.ReadToEnd(); } catch { }
                int code = 0;
                try { code = (int)((System.Net.HttpWebResponse)resp).StatusCode; } catch { }
                bool hijack = IsPortalHijack(host, body, code);
                resp.Close();
                return new ProbeResult
                {
                    Ok = code == 200 && !hijack,
                    Code = code,
                    FinalHost = host,
                    PortalHijack = hijack,
                    Body = body
                };
            }
            catch
            {
                return new ProbeResult { Ok = false, Code = 0 };
            }
        }

        private static bool IsPortalHijack(string host, string body, int code)
        {
            try
            {
                if (!string.IsNullOrEmpty(host) && (host.IndexOf("10.168.6.10") >= 0 || host.IndexOf("10.30.1.19") >= 0)) return true;
                if (string.IsNullOrEmpty(body)) return false;
                string low = body.ToLowerInvariant();
                if (low.IndexOf("dr.com") >= 0 || low.IndexOf("drcom") >= 0) return true;
                if (low.IndexOf("wlanuserip") >= 0) return true;
                if (code == 302 || code == 301) return true;
                return false;
            }
            catch { return false; }
        }

        public static bool HasInternet(AppConfig cfg)
        {
            bool hijacked;
            return HasInternet(cfg, out hijacked);
        }

        public static bool HasInternet(AppConfig cfg, out bool portalHijacked)
        {
            // 任何一端出现门户劫持（302 到 10.30.1.19 / 10.168.6.10 或返回门户页）都说明
            // 当前未认证，此时必须判为离线并触发登录。
            // 注意：校园网未认证时会对部分白名单站点（如 baidu.com）放行真实 HTTP 200，
            // 所以不能再用「任意一个探针 200 即在线」的旧逻辑，必须用带内容校验的
            // 探针（generate_204 / success.txt / connecttest.txt）作为依据。
            //
            // portalHijacked 只在看到明确的门户劫持页面时为 true；如果所有探针只是超时，
            // 返回 false 且 portalHijacked=false，由调用方结合门户 session 状态判断，
            // 避免探针偶发超时被误判成离线而反复重登/弹通知。
            portalHijacked = false;
            foreach (string url in cfg.probeUrls)
            {
                ProbeResult r = Probe(url, cfg.probeTimeoutMs);
                if (r.PortalHijack)
                {
                    Logger.Log("probe " + url + " -> HTTP " + r.Code + " (portal hijack)");
                    portalHijacked = true;
                    return false;
                }
                if (r.Ok && IsStrictInternetEvidence(url, r))
                    return true;
                Logger.Log("probe " + url + " -> HTTP " + r.Code);
            }
            return false;
        }

        // 只有能验证「确实连到了目标站点自身内容」的探针才算数。
        private static bool IsStrictInternetEvidence(string url, ProbeResult r)
        {
            string u = (url ?? "").ToLowerInvariant();
            string body = r.Body ?? "";
            if (u.IndexOf("msftconnecttest.com") >= 0)
                return body.IndexOf("Microsoft Connect Test", StringComparison.OrdinalIgnoreCase) >= 0;
            if (u.IndexOf("captive.apple.com") >= 0)
                return body.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0;
            if (u.IndexOf("generate_204") >= 0 || u.IndexOf("gstatic.com") >= 0)
                return r.Code == 204 || body.Trim().Length == 0;
            // 百度等国内大站常被校园网白名单放行，未认证也能返回真实 200，不能单独作为在线依据。
            if (u.IndexOf("baidu.com") >= 0) return false;
            return true;
        }

        private static Dictionary<string, object> ParseJson(string body)
        {
            if (string.IsNullOrEmpty(body)) return null;
            Match m = Regex.Match(body, @"\{[\s\S]*\}");
            if (!m.Success) return null;
            try { return json.Deserialize<Dictionary<string, object>>(m.Value); }
            catch { return null; }
        }

        // Minimal bare GET close to a browser <script> tag. HttpWebRequest shares the
        // CookieContainer; the Dr.COM gateway only recognizes a login request after the
        // homepage/loadConfig handshake on this session.
        private static string GetTextBare(string url, int timeoutMs, string referer)
        {
            return GetTextBare(url, timeoutMs, referer, null);
        }

        private static string GetTextBare(string url, int timeoutMs, string referer, string bindIp)
        {
            try
            {
                System.Net.HttpWebRequest req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                ApplyBind(req, bindIp);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.CookieContainer = jar;
                req.Accept = "*/*";
                req.AutomaticDecompression = System.Net.DecompressionMethods.None;
                req.KeepAlive = false;
                req.Proxy = null;
                req.UserAgent = "Mozilla/5.0 (ZzuliAutoLogin)";
                if (!string.IsNullOrEmpty(referer)) { try { req.Referer = referer; } catch { } }
                System.Net.WebResponse resp = req.GetResponse();
                using (var sr = new System.IO.StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch
            {
                return "";
            }
        }

        public static PortalSite SiteFor(AppConfig cfg, bool wired)
        {
            PortalSite s = new PortalSite();
            if (wired)
            {
                s.Portal = string.IsNullOrEmpty(cfg.portalWired) ? "http://10.30.1.19" : cfg.portalWired;
                s.Api = string.IsNullOrEmpty(cfg.portalWiredApi) ? "http://10.30.1.19:801" : cfg.portalWiredApi;
            }
            else
            {
                s.Portal = cfg.portal;
                s.Api = cfg.portalApi;
            }
            return s;
        }

        public static Dictionary<string, object> PortalStatus(AppConfig cfg, PortalSite site)
        {
            string url = site.Portal + "/drcom/chkstatus?callback=drstatus&v=12345&lang=zh&jsVersion=4.X";
            string body = GetTextBare(url, 6000, site.Portal + "/");
            if (string.IsNullOrEmpty(body))
            {
                Logger.Log("chkstatus: no response (portal unreachable)");
                return null;
            }
            Dictionary<string, object> st = ParseJson(body);
            if (st == null)
                Logger.Log("chkstatus: unparsable body: " + body.Substring(0, Math.Min(80, body.Length)));
            return st;
        }

        // Authoritative online check via the portal session status.
        // result=1 -> online; result=0 (or missing) -> not authenticated / kicked.
        public static bool IsSessionOnline(AppConfig cfg, PortalSite site)
        {
            Dictionary<string, object> st = PortalStatus(cfg, site);
            if (st == null) return false;
            object res;
            if (st.TryGetValue("result", out res))
            {
                string rs = Convert.ToString(res);
                bool online = rs == "1" || rs == "ok";
                Logger.Log("chkstatus [" + site.Portal + "] result=" + rs + " -> " + (online ? "session online" : "not authenticated"));
                return online;
            }
            Logger.Log("chkstatus: result field missing");
            return false;
        }

        // Dr.COM encrypt: XOR every char code with the IP-derived key, output hex.
        public static string EncByIp(string s, string ip)
        {
            int key = 0;
            if (!string.IsNullOrEmpty(ip))
            {
                foreach (char c in ip) key ^= (int)c;
            }
            string outp = "";
            foreach (char c in s)
            {
                int ch = (int)c ^ key;
                outp += ch.ToString("x2");
            }
            return outp;
        }

        private static string Q(string v)
        {
            return HttpUtility.UrlEncode(v == null ? "" : v);
        }

        // Build the login JSONP query.
        // Encrypted (XOR by IP) parameters: user_account, user_password, wlan_user_ip,
        // wlan_user_ipv6, wlan_vlan_id, wlan_ac_ip, wlan_ac_name, authex_enable,
        // jsVersion, captcha, lang, program_index, page_index, wlan_user_ssid, wlan_user_areaid.
        // Plain numeric / fixed parameters: login_method, terminal_type, wlan_user_mac,
        // wlan_user_mac, callback, v, lang(plain duplicate), encrypt.
        private static string BuildLoginQuery(Dictionary<string, string> enc, Dictionary<string, string> plain, string ip)
        {
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, string> kv in enc)
                parts.Add(Q(kv.Key) + "=" + Q(EncByIp(kv.Value, ip)));
            foreach (KeyValuePair<string, string> kv in plain)
                parts.Add(Q(kv.Key) + "=" + Q(kv.Value));
            return string.Join("&", parts);
        }

        public static PortalContext LoadContext(AppConfig cfg, PortalSite site, string localIp, string localMac, bool wired)
        {
            PortalContext ctx = new PortalContext();
            ctx.Ip = localIp;
            ctx.Mac = localMac;
            string home = GetTextBare(site.Portal + "/", 6000, site.Portal + "/", localIp);
            if (!string.IsNullOrEmpty(home))
            {
                string vlan = Pick(home, "vlanid");
                if (!string.IsNullOrEmpty(vlan)) ctx.Vlan = vlan;
                string ip = Pick(home, "v46ip");
                if (!string.IsNullOrEmpty(ip)) ctx.Ip = ip;
            }
            Logger.Log("warmup home: vlan=" + ctx.Vlan + " ip=" + ctx.Ip + " cookies=" + jar.GetCookies(new Uri(site.Portal)).Count);

            Dictionary<string, string> enc = new Dictionary<string, string>();
            enc["wlan_vlan_id"] = ctx.Vlan;
            enc["wlan_user_ip"] = ctx.Ip;
            enc["wlan_user_ipv6"] = "";
            enc["wlan_user_ssid"] = cfg.ssid;
            enc["wlan_user_areaid"] = "";
            enc["wlan_ac_ip"] = "";
            enc["wlan_ac_name"] = "";
            enc["wlan_ap_mac"] = "";
            enc["gw_id"] = "000000000000";
            enc["jsVersion"] = "4.2.2";

            Dictionary<string, string> plain = new Dictionary<string, string>();
            plain["wlan_user_mac"] = "000000000000";
            plain["callback"] = "drcfg";
            plain["encrypt"] = "1";

            string url = site.Api + "/eportal/portal/page/loadConfig?" + BuildLoginQuery(enc, plain, ctx.Ip);
            Dictionary<string, object> j = ParseJson(GetTextBare(url, 8000, site.Portal + "/", localIp));
            if (j != null && j.ContainsKey("data"))
            {
                Dictionary<string, object> data = j["data"] as Dictionary<string, object>;
                if (data != null)
                {
                    ctx.ProgramIndex = Str(data, "program_index");
                    ctx.PageIndex = Str(data, "page_index");
                    string lm = Str(data, "login_method");
                    if (!string.IsNullOrEmpty(lm)) ctx.LoginMethod = lm;
                    string prefix = Str(data, "account_prefix");
                    ctx.AccountPrefix = prefix == "1";
                    string rm = Str(data, "register_mode");
                    if (!string.IsNullOrEmpty(rm)) ctx.RegisterMode = rm;
                    string al = Str(data, "ac_logout");
                    if (!string.IsNullOrEmpty(al)) ctx.AcLogout = al;
                }
            }
            else
            {
                Logger.Log("loadConfig no context");
            }
            return ctx;
        }

        public static LoginResult Login(AppConfig cfg, PortalSite site, string localIp, string localMac, bool wired)
        {
            if (string.IsNullOrEmpty(localIp)) return new LoginResult { Ok = false, Msg = "no local IP" };
            // Warm the portal session on this source IP before authenticating: the Dr.COM
            // gateway rejects a login request that skips the homepage/loadConfig handshake.
            GetTextBare(site.Portal + "/", 6000, site.Portal + "/", localIp);
            PortalContext ctx = LoadContext(cfg, site, localIp, localMac, wired);
            Logger.Log("portal ctx [" + site.Portal + "]: program=" + ctx.ProgramIndex + " page=" + ctx.PageIndex + " method=" + ctx.LoginMethod + " prefix=" + ctx.AccountPrefix + " ip=" + ctx.Ip + " mac=" + ctx.Mac);

            // Account: bare student ID. Wired portal has no operator selection, so no
            // suffix is appended there. Wireless appends the chosen operator suffix, the
            // same way the login page builds prefixAccount = prefix + user + suffix.
            // (Login page ISP_select: @zzulis 校园网 / @cmcc / @unicom / @telecom / @other)
            string suffix = wired ? "" : (string.IsNullOrEmpty(cfg.accountSuffix) ? "@zzulis" : cfg.accountSuffix);
            string account = cfg.username + suffix;
            if (ctx.AccountPrefix) account = ",0," + account;
            // Never log the raw account: it contains the student ID (credential).
            Logger.Log("login account: prefix=" + (ctx.AccountPrefix ? ",0," : "") + " user=***" + suffix + " (" + (wired ? "wired, no operator" : "wireless, suffix=" + suffix) + ")");

            Dictionary<string, string> enc = new Dictionary<string, string>();
            enc["user_account"] = account;
            enc["user_password"] = cfg.password;
            enc["wlan_user_ip"] = string.IsNullOrEmpty(ctx.Ip) ? localIp : ctx.Ip;
            enc["wlan_user_ipv6"] = "";
            enc["wlan_vlan_id"] = string.IsNullOrEmpty(ctx.Vlan) ? "0" : ctx.Vlan;
            enc["wlan_ac_ip"] = "";
            enc["wlan_ac_name"] = "";
            enc["authex_enable"] = "";
            enc["jsVersion"] = "4.2.2";
            enc["captcha"] = "";
            enc["lang"] = "zh-cn";
            enc["program_index"] = ctx.ProgramIndex;
            enc["page_index"] = ctx.PageIndex;

            Dictionary<string, string> plain = new Dictionary<string, string>();
            if (wired)
            {
                // Wired portal (10.30.1.19): values verified against the wired portal.
                plain["login_method"] = "20";
                plain["terminal_type"] = "20";
                plain["wlan_user_mac"] = "212121212121212121212121";
            }
            else
            {
                // Wireless portal (10.168.6.10): mirror the login page (a40.js login_portal):
                // login_method comes from loadConfig (1 = portal protocol), terminal_type
                // 1 = PC browser, wlan_user_mac = real adapter MAC, wlan_vlan_id from home.
                // Sending login_method=20 there returns "Portal协议认证成功！" but leaves
                // the client's traffic hijacked (pseudo-online).
                string lm = string.IsNullOrEmpty(ctx.LoginMethod) ? "1" : ctx.LoginMethod;
                string mac = (localMac ?? "").Replace(":", "").Replace("-", "").ToUpperInvariant();
                if (mac.Length != 12) mac = "000000000000";
                plain["login_method"] = lm;
                plain["terminal_type"] = "1";
                plain["wlan_user_mac"] = mac;
            }
            plain["callback"] = "cb";
            plain["encrypt"] = "1";
            Logger.Log("login params: method=" + plain["login_method"] + " terminal_type=" + plain["terminal_type"] + " vlan=" + enc["wlan_vlan_id"] + " macTail=" + (wired ? plain["wlan_user_mac"] : plain["wlan_user_mac"]).Substring(Math.Max(0, plain["wlan_user_mac"].Length - 6)));

            string url = site.Api + "/eportal/portal/login?" + BuildLoginQuery(enc, plain, ctx.Ip);
            // Do not print the full login URL / encrypted debug values: the XOR-by-IP
            // encoding is reversible, so logging them would leak the account password.
            Logger.Log("login request: " + site.Api + "/eportal/portal/login");
            string body = GetTextBare(url, 10000, site.Portal + "/", localIp);
            Dictionary<string, object> j = ParseJson(body);
            bool ok = false;
            string msg = "";
            if (j != null)
            {
                object res;
                if (j.TryGetValue("result", out res))
                {
                    string rs = Convert.ToString(res);
                    ok = rs == "1" || rs == "ok";
                }
                if (j.TryGetValue("msg", out res)) msg = Convert.ToString(res);
            }
            Logger.Log("login response: " + (string.IsNullOrEmpty(body) ? "request failed" : "received"));
            if (ok) return new LoginResult { Ok = true, Raw = body.Substring(0, Math.Min(300, body.Length)) };
            return new LoginResult { Ok = false, Msg = msg.Length > 0 ? msg : "portal rejected", Raw = body.Substring(0, Math.Min(200, body.Length)) };
        }

        // Log a session out of the portal (mirrors logout_portal() in the portal JS:
        // GET /eportal/portal/logout with the same XOR-by-IP encryption as login).
        // targetIp is the IP whose session should be cleared. It may differ from this
        // machine's current source IP when we try to clear a session that was left behind
        // on the other link (e.g. wired session still held by the AC after the cable dropped).
        // 1) AC-level logout declared on the portal home page (authlogouttype=1):
        //    GET http://<portal>:<authlogoutport><authlogoutpath>?<authlogoutparam>
        //    answer is a tiny HTML page "Logout succeed." (verified against the wired portal).
        //    This call is keyed by the request's source IP.
        // 2) fallback: the eportal portal/logout JSON API (mirrors logout_portal() in the
        //    portal JS: GET /eportal/portal/logout, same XOR-by-IP encryption as login).
        // targetIp is the IP whose session should be cleared. It may differ from this
        // machine's current source IP when we try to clear a session that was left behind
        // on the other link (e.g. wired session still held by the AC after the cable dropped).
        public static LogoutResult Logout(AppConfig cfg, PortalSite site, string localIp, string localMac, bool wired, string targetIp)
        {
            if (string.IsNullOrEmpty(localIp) && string.IsNullOrEmpty(targetIp))
                return new LogoutResult { Ok = false, Msg = "no local IP" };
            // warm the portal session (cookies) on this source IP first, same as login
            string home = GetTextBare(site.Portal + "/", 6000, site.Portal + "/", localIp);

            string lpath = Pick(home, "authlogoutpath");
            if (!string.IsNullOrEmpty(lpath))
            {
                string lport = Pick(home, "authlogoutport");
                if (string.IsNullOrEmpty(lport)) lport = "801";
                string lparam = Pick(home, "authlogoutparam");
                string host = site.Portal ?? "";
                int scheme = host.IndexOf("://");
                if (scheme >= 0) host = host.Substring(scheme + 3);
                int slash = host.IndexOf('/');
                if (slash >= 0) host = host.Substring(0, slash);
                string sep = lpath.IndexOf('?') >= 0 ? "&" : "?";
                string url = "http://" + host + ":" + lport + lpath + (string.IsNullOrEmpty(lparam) ? "" : sep + lparam);
                Logger.Log("logout request (source ip=" + localIp + ", wired=" + wired + ")");
                string body = GetTextBare(url, 8000, site.Portal + "/", localIp);
                string one = (body ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                string shown = one.Length > 120 ? one.Substring(0, 120) : one;
                bool ok = one.IndexOf("Logout succeed", StringComparison.OrdinalIgnoreCase) >= 0
                    || one.IndexOf("logout success", StringComparison.OrdinalIgnoreCase) >= 0
                    || one.IndexOf("注销成功") >= 0;
                Logger.Log("logout result: " + (ok ? "accepted" : "rejected"));
                if (ok) return new LogoutResult { Ok = true, Msg = "Logout succeed", Raw = shown };
            }

            PortalContext ctx = LoadContext(cfg, site, localIp, localMac, wired);
            if (!string.IsNullOrEmpty(targetIp)) ctx.Ip = targetIp;

            string mac = (localMac ?? "").Replace(":", "").Replace("-", "").ToUpperInvariant();
            if (mac.Length != 12) mac = "000000000000";

            Dictionary<string, string> enc = new Dictionary<string, string>();
            enc["login_method"] = string.IsNullOrEmpty(ctx.LoginMethod) ? (wired ? "20" : "1") : ctx.LoginMethod;
            enc["user_account"] = "drcom";
            enc["user_password"] = "123";
            enc["ac_logout"] = string.IsNullOrEmpty(ctx.AcLogout) ? "0" : ctx.AcLogout;
            enc["register_mode"] = string.IsNullOrEmpty(ctx.RegisterMode) ? "1" : ctx.RegisterMode;
            enc["wlan_user_ip"] = ctx.Ip;
            enc["wlan_user_ipv6"] = "";
            enc["wlan_vlan_id"] = string.IsNullOrEmpty(ctx.Vlan) ? "0" : ctx.Vlan;
            enc["wlan_user_mac"] = wired ? "212121212121212121212121" : mac;
            enc["wlan_ac_ip"] = "";
            enc["wlan_ac_name"] = "";
            enc["program_index"] = ctx.ProgramIndex;
            enc["page_index"] = ctx.PageIndex;
            enc["jsVersion"] = "4.2.2";

            Dictionary<string, string> plain = new Dictionary<string, string>();
            plain["callback"] = "drout";
            plain["encrypt"] = "1";

            string apiUrl = site.Api + "/eportal/portal/logout?" + BuildLoginQuery(enc, plain, ctx.Ip);
            Logger.Log("logout request: " + site.Api + "/eportal/portal/logout (target ip=" + ctx.Ip + ", wired=" + wired + ")");
            string apiBody = GetTextBare(apiUrl, 8000, site.Portal + "/", localIp);
            Dictionary<string, object> j = ParseJson(apiBody);
            bool ok2 = false;
            string msg = "";
            if (j != null)
            {
                object res;
                if (j.TryGetValue("result", out res))
                {
                    string rs = Convert.ToString(res);
                    ok2 = rs == "1" || rs == "ok";
                }
                if (j.TryGetValue("msg", out res)) msg = Convert.ToString(res);
            }
            Logger.Log("logout result (eportal api): " + (ok2 ? "accepted" : "rejected"));
            return new LogoutResult { Ok = ok2, Msg = msg.Length > 0 ? msg : "portal rejected", Raw = (apiBody ?? "").Substring(0, Math.Min(200, (apiBody ?? "").Length)) };
        }

        private static string Pick(string body, string name)
        {
            Match m = Regex.Match(body, name + @"\s*=\s*'?""?([^'""\s;]+)");
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : "";
        }
    }
}


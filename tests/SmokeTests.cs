using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    // Offline tests only: synthetic credentials, local loopback HTTP server, no real network,
    // no registry or user config writes.
    internal static class SmokeTests
    {
        private static void Require(bool condition, string name)
        {
            if (!condition) throw new Exception("FAIL: " + name);
            Console.WriteLine("PASS: " + name);
        }

        private sealed class Reply
        {
            public byte[] Body = new byte[0];
            public int Status = 200;
            public string RateRemaining = null;
            public bool Truncate = false;
            public int DelayMs = 0;
        }

        private sealed class MiniHttp : IDisposable
        {
            private readonly TcpListener listener;
            private readonly Thread thread;
            private readonly Dictionary<string, Reply> routes;
            private volatile bool stop = false;
            public readonly int Port;

            public MiniHttp(Dictionary<string, Reply> routes)
            {
                this.routes = routes;
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                thread = new Thread(Loop);
                thread.IsBackground = true;
                thread.Start();
            }

            private void Loop()
            {
                while (!stop)
                {
                    try
                    {
                        using (TcpClient client = listener.AcceptTcpClient())
                        {
                            client.ReceiveTimeout = 5000;
                            client.SendTimeout = 5000;
                            using (NetworkStream stream = client.GetStream())
                            {
                                StringBuilder request = new StringBuilder();
                                byte[] one = new byte[1];
                                while (request.Length < 8192)
                                {
                                    int n = stream.Read(one, 0, 1);
                                    if (n <= 0) break;
                                    request.Append((char)one[0]);
                                    string s = request.ToString();
                                    if (s.EndsWith("\r\n\r\n", StringComparison.Ordinal)) break;
                                }
                                string line = request.ToString().Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
                                string[] parts = line.Split(' ');
                                string path = parts.Length >= 2 ? parts[1] : "/";
                                Reply reply;
                                if (!routes.TryGetValue(path, out reply)) reply = new Reply { Status = 404, Body = Encoding.UTF8.GetBytes("not found") };
                                if (reply.DelayMs > 0) Thread.Sleep(reply.DelayMs);
                                string reason = reply.Status == 200 ? "OK" : (reply.Status == 404 ? "Not Found" : (reply.Status == 403 ? "Forbidden" : (reply.Status == 429 ? "Too Many Requests" : "Error")));
                                int declared = reply.Truncate ? reply.Body.Length * 2 : reply.Body.Length;
                                StringBuilder head = new StringBuilder();
                                head.Append("HTTP/1.1 ").Append(reply.Status).Append(' ').Append(reason).Append("\r\n");
                                head.Append("Content-Length: ").Append(declared).Append("\r\n");
                                if (reply.RateRemaining != null) head.Append("X-RateLimit-Remaining: ").Append(reply.RateRemaining).Append("\r\n");
                                head.Append("Content-Type: application/octet-stream\r\nConnection: close\r\n\r\n");
                                byte[] hb = Encoding.ASCII.GetBytes(head.ToString());
                                stream.Write(hb, 0, hb.Length);
                                stream.Write(reply.Body, 0, reply.Body.Length);
                                stream.Flush();
                            }
                        }
                    }
                    catch (IOException) { if (stop) break; }
                    catch (SocketException) { if (stop) break; }
                    catch (ObjectDisposedException) { break; }
                }
            }

            public void Dispose()
            {
                stop = true;
                try { listener.Stop(); } catch { }
                try { thread.Join(1000); } catch { }
            }
        }

        private static string SelfPath()
        {
            return Process.GetCurrentProcess().MainModule.FileName;
        }

        private static Dictionary<string, Reply> RoutesFor(string version, byte[] installerBytes, string sumsText)
        {
            string name = "ZzuliAutoLogin-v" + version + "-Setup-x64.exe";
            Dictionary<string, Reply> routes = new Dictionary<string, Reply>();
            routes["/v" + version + "/SHA256SUMS.txt"] = new Reply { Body = Encoding.UTF8.GetBytes(sumsText) };
            routes["/v" + version + "/" + name] = new Reply { Body = installerBytes };
            return routes;
        }

        private static UpdateException ExpectUpdateError(Action action, string name)
        {
            try { action(); }
            catch (UpdateException ex)
            {
                Console.WriteLine("PASS: " + name + " (" + ex.Kind + ")");
                return ex;
            }
            throw new Exception("FAIL: " + name + " (no UpdateException)");
        }

        public static int Main()
        {
            try
            {
                string currentVersion = AppInfo.Version;
                string expectedVersion = Environment.GetEnvironmentVariable("ZZULI_EXPECTED_VERSION");
                Require(!string.IsNullOrEmpty(currentVersion) && currentVersion != "dev", "assembly version available");
                if (!string.IsNullOrEmpty(expectedVersion))
                    Require(currentVersion == expectedVersion, "assembly version matches VERSION");

                const string sample = "TEST_ONLY_Dpapi_9!_example";
                AppConfig c = new AppConfig { username = "test-user", password = sample };
                string json = c.SerializeForDisk();
                Dictionary<string, object> fields = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                Require(!fields.ContainsKey("password") && !json.Contains(sample), "no cleartext password field");
                Require(!string.IsNullOrEmpty(fields["passwordProtected"] as string), "DPAPI ciphertext present");
                bool legacy;
                AppConfig back = AppConfig.DeserializeForDisk(json, out legacy);
                Require(!legacy && back.password == sample && back.username == c.username, "DPAPI round trip");
                Require(back.autoCheckUpdates && !back.autoInstallUpdates, "update defaults present in round trip");
                fields.Remove("autoCheckUpdates");
                fields.Remove("autoInstallUpdates");
                AppConfig oldSettings = AppConfig.DeserializeForDisk(new JavaScriptSerializer().Serialize(fields), out legacy);
                Require(oldSettings.autoCheckUpdates && !oldSettings.autoInstallUpdates, "legacy config gets update defaults");
                AppConfig custom = back.Clone();
                custom.autoCheckUpdates = false;
                custom.autoInstallUpdates = true;
                AppConfig customBack = AppConfig.DeserializeForDisk(custom.SerializeForDisk(), out legacy);
                Require(!customBack.autoCheckUpdates && customBack.autoInstallUpdates, "update settings persist");
                AppConfig copied = new AppConfig();
                copied.CopyFrom(custom);
                Require(!copied.autoCheckUpdates && copied.autoInstallUpdates, "update settings copied on reload");

                fields.Remove("passwordProtected");
                fields["password"] = sample;
                AppConfig old = AppConfig.DeserializeForDisk(new JavaScriptSerializer().Serialize(fields), out legacy);
                Require(legacy && old.password == sample && !old.SerializeForDisk().Contains(sample), "legacy migration");
                fields.Remove("passwordProtected");
                fields["passwordProtected"] = "AAAA";
                fields["password"] = "legacy-should-not-win";
                bool rejected = false;
                try { AppConfig.DeserializeForDisk(new JavaScriptSerializer().Serialize(fields), out legacy); }
                catch { rejected = true; }
                Require(rejected, "corrupt DPAPI ciphertext rejected without legacy fallback");
                string qdir = Path.Combine(Path.GetTempPath(), "ZzuliQuarantine-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(qdir);
                string qfile = Path.Combine(qdir, "config.json");
                string qdest = qfile + ".unreadable";
                try
                {
                    File.WriteAllText(qfile, "{\"passwordProtected\":\"AAAA\"}");
                    string saved = AppConfig.PreserveUnreadable(qfile);
                    Require(saved == qdest && File.Exists(qdest) &&
                        File.ReadAllText(qdest) == "{\"passwordProtected\":\"AAAA\"}", "unreadable config preserved");
                    File.WriteAllText(qfile, "changed");
                    string saved2 = AppConfig.PreserveUnreadable(qfile);
                    Require(saved2 != qdest && saved2.StartsWith(qdest + ".") && File.Exists(saved2) &&
                        File.ReadAllText(qdest) == "{\"passwordProtected\":\"AAAA\"}" &&
                        File.ReadAllText(saved2) == "changed", "each distinct unreadable config preserved");
                    int countBefore = Directory.GetFiles(qdir).Length;
                    string saved3 = AppConfig.PreserveUnreadable(qfile);
                    Require(saved3 == saved2 && Directory.GetFiles(qdir).Length == countBefore, "duplicate unreadable config not copied again");
                }
                finally { try { Directory.Delete(qdir, true); } catch { } }
                c.reconnectBackoffSec = new int[] { -1 };
                c.netMode = "invalid";
                c.theme = "invalid";
                c.ApplyDefaults();
                Require(c.reconnectBackoffSec[0] == 15 && c.netMode == "auto" && c.theme == "system", "invalid settings normalization");
                List<DiagRow> rows = NetDiag.CreateRows(true);
                List<DiagRow> snap = NetDiag.Snapshot(rows);
                rows[0].Result = "changed";
                Require(snap.Count == 8 && snap[0].Result != rows[0].Result, "eight independent diagnostic snapshot rows");
                Require(NetDiag.ExternalResponseLevel(120) == 1 && NetDiag.ExternalResponseLevel(1200) == 2 && NetDiag.ExternalResponseLevel(-1) == 3, "external response classification");
                Logger.SetSecrets("test-user", sample);
                Require(!Logger.Redact("https://test.invalid/?password=" + Uri.EscapeDataString(sample)).Contains(Uri.EscapeDataString(sample)), "encoded secret redaction");

                // Version parsing / semantic comparison
                string norm;
                Require(VersionUtil.TryNormalizeStable("2.4.0", out norm) && norm == "2.4.0", "stable version parse");
                Require(VersionUtil.TryParseReleaseTag("v2.10.0", out norm) && norm == "2.10.0", "release tag parse");
                Require(!VersionUtil.TryNormalizeStable("2.4.0-beta", out norm), "prerelease version rejected");
                Require(!VersionUtil.TryParseReleaseTag("2.4.0", out norm), "tag without v rejected");
                Require(!VersionUtil.TryParseReleaseTag("vv2.4.0", out norm), "double-v tag rejected");
                Require(!VersionUtil.TryParseReleaseTag("V2.4.0", out norm), "uppercase-v tag rejected");
                Require(!VersionUtil.TryNormalizeStable("v2.4.0", out norm), "v-prefixed local version rejected");
                Require(NetUtil.IsIgnoredAdapter("Meta Tunnel", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet), "proxy TUN adapter ignored");
                Require(NetUtil.IsIgnoredAdapter("Wintun Userspace Tunnel", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet), "Wintun adapter ignored");
                Require(NetUtil.IsIgnoredAdapter("Hyper-V Virtual Ethernet Adapter", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet), "Hyper-V adapter ignored");
                Require(!NetUtil.IsIgnoredAdapter("Realtek USB GbE Family Controller", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet), "physical wired adapter kept");
                Require(!NetUtil.IsIgnoredAdapter("Intel(R) Wireless-AC 9560 160MHz", System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211), "physical wireless adapter kept");
                Require(!NetUtil.IsUsableIPv4(System.Net.IPAddress.Parse("198.18.0.1")), "benchmark/TUN IPv4 ignored");
                Require(NetUtil.IsUsableIPv4(System.Net.IPAddress.Parse("172.21.1.238")), "campus IPv4 accepted");
                Require(VersionUtil.IsNewer("2.10.0", "2.9.9") && !VersionUtil.IsNewer("2.4.0", "2.4.0") && !VersionUtil.IsNewer("2.3.9", "2.4.0"), "semantic version comparison");
                Require(VersionUtil.StampMatches("2.4.0.0", "2.4.0") && VersionUtil.StampMatches("2.4.0", "2.4.0") && !VersionUtil.StampMatches("2.4.1.0", "2.4.0"), "version stamp matching");

                // GitHub release JSON handling
                const string latest = "{\"tag_name\":\"v9.8.7\",\"draft\":false,\"prerelease\":false}";
                UpdateInfo found = UpdateClient.EvaluateLatestRelease(latest, currentVersion);
                Require(found != null && found.Version == "9.8.7", "latest release update detected");
                Require(UpdateClient.EvaluateLatestRelease("{\"tag_name\":\"v0.0.1\",\"draft\":false,\"prerelease\":false}", currentVersion) == null, "older release ignored");
                Require(UpdateClient.EvaluateLatestRelease("{\"tag_name\":\"v9.9.9\",\"draft\":false,\"prerelease\":true}", currentVersion) == null, "prerelease ignored");
                Require(UpdateClient.EvaluateLatestRelease("{\"tag_name\":\"v9.9.9\",\"draft\":true,\"prerelease\":false}", currentVersion) == null, "draft ignored");
                UpdateException invalidTag = ExpectUpdateError(delegate { UpdateClient.EvaluateLatestRelease("{\"tag_name\":\"v9.9.9-beta\",\"draft\":false,\"prerelease\":false}", currentVersion); }, "prerelease tag rejected");
                Require(invalidTag.Kind == UpdateErrorKind.InvalidData, "prerelease tag kind");

                // Atom release feed fallback (no GitHub API rate limit)
                const string atomXml = "<feed><entry><link rel=\"alternate\" href=\"https://github.com/moaiCode/zzuli-autologin/releases/tag/v9.9.9-beta\"/><title>v9.9.9-beta</title></entry><entry><link rel=\"alternate\" href=\"https://github.com/moaiCode/zzuli-autologin/releases/tag/v9.8.7\"/><title>v9.8.7</title></entry></feed>";
                UpdateInfo atomFound = UpdateClient.EvaluateLatestAtom(atomXml, currentVersion);
                Require(atomFound != null && atomFound.Version == "9.8.7" && atomFound.Tag == "v9.8.7", "atom feed fallback detects latest stable");
                Require(UpdateClient.EvaluateLatestAtom("<feed><entry><link href=\"https://github.com/moaiCode/zzuli-autologin/releases/tag/v0.0.1\"/></entry></feed>", currentVersion) == null, "atom feed ignores older release");
                UpdateException atomBad = ExpectUpdateError(delegate { UpdateClient.EvaluateLatestAtom("<feed></feed>", currentVersion); }, "empty atom feed rejected");
                Require(atomBad.Kind == UpdateErrorKind.InvalidData, "empty atom feed kind");
                Require(UpdateClient.JoinRoot("https://gh-proxy.com/", "https://github.com/moaiCode/zzuli-autologin/releases/download/") == "https://gh-proxy.com/https://github.com/moaiCode/zzuli-autologin/releases/download/", "domestic mirror URL built");

                // HTTP error mapping
                Require(UpdateClient.ErrorForHttpFailure(403, "0", "检查更新").Kind == UpdateErrorKind.RateLimited, "403 rate limit mapped");
                Require(UpdateClient.ErrorForHttpFailure(429, null, "检查更新").Kind == UpdateErrorKind.RateLimited, "429 rate limit mapped");
                Require(UpdateClient.ErrorForHttpFailure(404, null, "检查更新").Kind == UpdateErrorKind.NotFound, "404 mapped");
                Require(UpdateClient.ErrorForHttpFailure(500, null, "检查更新").Kind == UpdateErrorKind.Network, "500 mapped");

                // Checksum parsing
                string self = SelfPath();
                string selfHash = UpdateClient.ComputeSha256(self);
                string installerName = "ZzuliAutoLogin-v" + currentVersion + "-Setup-x64.exe";
                Require(UpdateClient.ParseChecksum(selfHash + "  " + installerName + "\r\n", installerName) == selfHash, "checksum line parsed");
                Require(UpdateClient.ParseChecksum(selfHash + " *" + installerName + "\n", installerName) == selfHash, "binary checksum line parsed");
                Require(UpdateClient.ParseChecksum(selfHash + "  other.exe\n", installerName) == null, "other checksum ignored");
                Require(UpdateClient.ParseChecksum("not-a-hash  " + installerName + "\n", installerName) == null, "malformed checksum rejected");
                Require(UpdateClient.InstallerMatchesVersion(self, currentVersion), "versioned installer metadata accepted");
                Require(!UpdateClient.InstallerMatchesVersion(self, "0.0.1"), "wrong installer metadata rejected");

                // Local loopback download tests (success, checksum, truncation, HTTP errors, version mismatch)
                byte[] selfBytes = File.ReadAllBytes(self);
                Dictionary<string, Reply> routes = RoutesFor(currentVersion, selfBytes, selfHash + "  " + installerName + "\r\n");
                using (MiniHttp server = new MiniHttp(routes))
                {
                    string baseUrl = "http://127.0.0.1:" + server.Port + "/";
                    int lastPct = -1;
                    string downloaded = UpdateClient.DownloadWithRoot(currentVersion, baseUrl, delegate(int p) { lastPct = p; });
                    Require(File.Exists(downloaded) && new FileInfo(downloaded).Length == selfBytes.Length && lastPct == 100, "loopback download and verification");
                    UpdateClient.CleanupDirectory(Path.GetDirectoryName(downloaded));
                }
                // Fallback: failed primary/mirror checksum & download should retry next source
                using (MiniHttp badServer = new MiniHttp(new Dictionary<string, Reply>()))
                using (MiniHttp goodServer = new MiniHttp(RoutesFor(currentVersion, selfBytes, selfHash + "  " + installerName + "\r\n")))
                {
                    string badBase = "http://127.0.0.1:" + badServer.Port + "/";
                    string goodBase = "http://127.0.0.1:" + goodServer.Port + "/";
                    string fallbackFile = UpdateClient.DownloadFromRoots(currentVersion, new string[] { badBase, goodBase }, new string[] { badBase, goodBase }, null);
                    Require(File.Exists(fallbackFile) && new FileInfo(fallbackFile).Length == selfBytes.Length, "mirror fallback download succeeds");
                    UpdateClient.CleanupDirectory(Path.GetDirectoryName(fallbackFile));

                    string[] ranked = UpdateClient.RankDownloadRoots(currentVersion, new string[] { badBase, goodBase });
                    Require(ranked.Length == 2 && ranked[0] == goodBase && ranked[1] == badBase, "speed probe ranks reachable mirror first");
                    string probedFile = UpdateClient.DownloadFromRoots(currentVersion, new string[] { badBase, goodBase }, new string[] { badBase, goodBase }, null, true);
                    Require(File.Exists(probedFile) && new FileInfo(probedFile).Length == selfBytes.Length, "probed download chooses working mirror");
                    UpdateClient.CleanupDirectory(Path.GetDirectoryName(probedFile));
                }
                Dictionary<string, Reply> slowRoutes = RoutesFor(currentVersion, selfBytes, selfHash + "  " + installerName + "\r\n");
                slowRoutes["/v" + currentVersion + "/" + installerName].DelayMs = 700;
                using (MiniHttp fastServer = new MiniHttp(RoutesFor(currentVersion, selfBytes, selfHash + "  " + installerName + "\r\n")))
                using (MiniHttp slowServer = new MiniHttp(slowRoutes))
                {
                    string fastBase = "http://127.0.0.1:" + fastServer.Port + "/";
                    string slowBase = "http://127.0.0.1:" + slowServer.Port + "/";
                    string[] speedRanked = UpdateClient.RankDownloadRoots(currentVersion, new string[] { slowBase, fastBase });
                    Require(speedRanked.Length == 2 && speedRanked[0] == fastBase, "speed probe prefers faster mirror");
                }
                Dictionary<string, Reply> badHash = RoutesFor(currentVersion, selfBytes, new string('0', 64) + "  " + installerName + "\r\n");
                using (MiniHttp server = new MiniHttp(badHash))
                {
                    string baseUrl = "http://127.0.0.1:" + server.Port + "/";
                    UpdateException ex = ExpectUpdateError(delegate { UpdateClient.DownloadWithRoot(currentVersion, baseUrl, null); }, "SHA256 mismatch rejected");
                    Require(ex.Kind == UpdateErrorKind.HashMismatch, "SHA256 mismatch kind");
                }
                Dictionary<string, Reply> missingSum = RoutesFor(currentVersion, selfBytes, selfHash + "  other.exe\r\n");
                using (MiniHttp server = new MiniHttp(missingSum))
                {
                    string baseUrl = "http://127.0.0.1:" + server.Port + "/";
                    UpdateException ex = ExpectUpdateError(delegate { UpdateClient.DownloadWithRoot(currentVersion, baseUrl, null); }, "missing checksum entry rejected");
                    Require(ex.Kind == UpdateErrorKind.InvalidData, "missing checksum kind");
                }
                Dictionary<string, Reply> truncated = RoutesFor(currentVersion, selfBytes, selfHash + "  " + installerName + "\r\n");
                truncated["/v" + currentVersion + "/" + installerName].Truncate = true;
                using (MiniHttp server = new MiniHttp(truncated))
                {
                    string baseUrl = "http://127.0.0.1:" + server.Port + "/";
                    UpdateException ex = ExpectUpdateError(delegate { UpdateClient.DownloadWithRoot(currentVersion, baseUrl, null); }, "truncated download rejected");
                    Require(ex.Kind == UpdateErrorKind.Network || ex.Kind == UpdateErrorKind.Timeout, "truncated download kind");
                }
                string wrongVersion = "9.9.9";
                string wrongName = "ZzuliAutoLogin-v" + wrongVersion + "-Setup-x64.exe";
                Dictionary<string, Reply> wrongStamp = RoutesFor(wrongVersion, selfBytes, selfHash + "  " + wrongName + "\r\n");
                using (MiniHttp server = new MiniHttp(wrongStamp))
                {
                    string baseUrl = "http://127.0.0.1:" + server.Port + "/";
                    UpdateException ex = ExpectUpdateError(delegate { UpdateClient.DownloadWithRoot(wrongVersion, baseUrl, null); }, "wrong installer version rejected");
                    Require(ex.Kind == UpdateErrorKind.InstallerInvalid, "wrong installer version kind");
                }
                Dictionary<string, Reply> notFound = new Dictionary<string, Reply>();
                notFound["/v" + currentVersion + "/SHA256SUMS.txt"] = new Reply { Status = 404, Body = Encoding.UTF8.GetBytes("missing") };
                using (MiniHttp server = new MiniHttp(notFound))
                {
                    string baseUrl = "http://127.0.0.1:" + server.Port + "/";
                    UpdateException ex = ExpectUpdateError(delegate { UpdateClient.DownloadWithRoot(currentVersion, baseUrl, null); }, "HTTP 404 mapped");
                    Require(ex.Kind == UpdateErrorKind.NotFound, "HTTP 404 kind");
                }
                Dictionary<string, Reply> limited = new Dictionary<string, Reply>();
                limited["/v" + currentVersion + "/SHA256SUMS.txt"] = new Reply { Status = 403, RateRemaining = "0", Body = Encoding.UTF8.GetBytes("limited") };
                using (MiniHttp server = new MiniHttp(limited))
                {
                    string baseUrl = "http://127.0.0.1:" + server.Port + "/";
                    UpdateException ex = ExpectUpdateError(delegate { UpdateClient.DownloadWithRoot(currentVersion, baseUrl, null); }, "HTTP 403 rate limit mapped");
                    Require(ex.Kind == UpdateErrorKind.RateLimited, "HTTP 403 rate limit kind");
                }

                Console.WriteLine("All offline smoke tests passed.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }
}
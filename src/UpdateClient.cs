using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    internal static class UpdateClient
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/moaiCode/zzuli-autologin/releases/latest";
        private const string DownloadBase = "https://github.com/moaiCode/zzuli-autologin/releases/download/";
        private const string ReleasesAtom = "https://github.com/moaiCode/zzuli-autologin/releases.atom";
        private static readonly string[] ReleaseFeedCandidates = new string[]
        {
            ReleasesAtom,
            "https://gh-proxy.org/" + ReleasesAtom,
            "https://ghfile.geekertao.top/" + ReleasesAtom,
            "https://tvv.tw/" + ReleasesAtom,
            "https://gh-proxy.com/" + ReleasesAtom
        };
        // Domestic GitHub release proxies. Production downloads probe these plus the
        // direct GitHub root in parallel and try the fastest reachable source first.
        // SHA256SUMS is fetched from GitHub directly first so downloads via mirrors are
        // still checked against the official checksum whenever github.com is reachable.
        private static readonly string[] AssetDownloadMirrors = new string[]
        {
            "https://gh-proxy.org/",
            "https://ghfile.geekertao.top/",
            "https://github-proxy.lixxing.top/",
            "https://ghm.078465.xyz/",
            "https://tvv.tw/",
            "https://gh-proxy.com/"
        };
        private const int NetworkTimeoutMs = 20000;
        private const int FeedTimeoutMs = 8000;
        private const int DownloadTimeoutMs = 30000;
        private const int ProbeTimeoutMs = 6000;
        private const int ProbeBytes = 256 * 1024;
        private const int SlowAbortWarmupMs = 6000;
        private const long SlowAbortMinBytes = 8L * 1024;
        private const long MinAbortBytesPerSec = 24L * 1024;
        private const long MinFreeSpaceBytes = 100L * 1024 * 1024;

        private static string EffectiveUserAgent()
        {
            string v = AppInfo.Version;
            return string.IsNullOrEmpty(v) || v == "dev" ? "ZzuliAutoLogin" : "ZzuliAutoLogin/" + v;
        }

        private static HttpWebRequest CreateRequest(string url, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = EffectiveUserAgent();
            bool api = url != null && url.IndexOf("api.github.com", StringComparison.OrdinalIgnoreCase) >= 0;
            req.Accept = api ? "application/vnd.github+json" : "*/*";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (req.RequestUri != null && req.RequestUri.IsLoopback) req.Proxy = null;
            return req;
        }

        internal static UpdateInfo EvaluateLatestRelease(string json, string currentVersion)
        {
            if (string.IsNullOrEmpty(json)) throw new UpdateException(UpdateErrorKind.InvalidData, "更新服务返回了空数据。");
            Dictionary<string, object> data;
            try
            {
                data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            }
            catch (Exception ex)
            {
                throw new UpdateException(UpdateErrorKind.InvalidData, "更新服务返回的数据无法解析。", ex);
            }
            if (data == null) throw new UpdateException(UpdateErrorKind.InvalidData, "更新服务返回的数据无法解析。");

            object value;
            if (data.TryGetValue("draft", out value) && value is bool && (bool)value)
                return null;
            if (data.TryGetValue("prerelease", out value) && value is bool && (bool)value)
                return null;

            string tag = data.TryGetValue("tag_name", out value) ? Convert.ToString(value) : "";
            string remote;
            if (!VersionUtil.TryParseReleaseTag(tag, out remote))
                throw new UpdateException(UpdateErrorKind.InvalidData, "最新发布标签不是正式语义化版本。");

            string local;
            if (!VersionUtil.TryNormalizeStable(currentVersion, out local))
                throw new UpdateException(UpdateErrorKind.InvalidData, "当前版本号格式无效。");

            if (!VersionUtil.IsNewer(remote, local)) return null;
            UpdateInfo info = new UpdateInfo();
            info.Version = remote;
            info.Tag = tag;
            return info;
        }

        // Fallback for GitHub API rate limits / blocked api.github.com: parse the public
        // releases Atom feed (direct or via a domestic mirror), which is not API-rate-limited.
        internal static UpdateInfo EvaluateLatestAtom(string xml, string currentVersion)
        {
            if (string.IsNullOrEmpty(xml)) throw new UpdateException(UpdateErrorKind.InvalidData, "更新服务返回了空数据。");
            string local;
            if (!VersionUtil.TryNormalizeStable(currentVersion, out local))
                throw new UpdateException(UpdateErrorKind.InvalidData, "当前版本号格式无效。");
            MatchCollection entries = Regex.Matches(xml, @"<entry\b[\s\S]*?</entry>", RegexOptions.IgnoreCase);
            if (entries.Count == 0) throw new UpdateException(UpdateErrorKind.InvalidData, "更新服务返回的数据无法解析。");
            foreach (Match entry in entries)
            {
                Match link = Regex.Match(entry.Value, @"href\s*=\s*[""'][^""']*/releases/tag/([^""'#?]+)[""']", RegexOptions.IgnoreCase);
                string tag = "";
                if (link.Success)
                {
                    tag = WebUtility.HtmlDecode(link.Groups[1].Value);
                    try { tag = Uri.UnescapeDataString(tag); } catch { }
                }
                else
                {
                    Match title = Regex.Match(entry.Value, @"<title>\s*([^<\s]+)", RegexOptions.IgnoreCase);
                    if (title.Success) tag = WebUtility.HtmlDecode(title.Groups[1].Value.Trim());
                }
                string remote;
                if (!VersionUtil.TryParseReleaseTag(tag, out remote)) continue;
                if (!VersionUtil.IsNewer(remote, local)) return null;
                UpdateInfo info = new UpdateInfo();
                info.Version = remote;
                info.Tag = tag;
                return info;
            }
            throw new UpdateException(UpdateErrorKind.InvalidData, "最新发布标签不是正式语义化版本。");
        }

        internal static UpdateException ErrorForHttpFailure(int statusCode, string rateRemaining, string context)
        {
            string prefix = string.IsNullOrEmpty(context) ? "" : context + "：";
            if ((statusCode == 403 || statusCode == 429) &&
                (statusCode == 429 || string.Equals(rateRemaining, "0", StringComparison.Ordinal)))
                return new UpdateException(UpdateErrorKind.RateLimited, prefix + "GitHub API 访问受限（已触发限流），请稍后再试。");
            if (statusCode == 404) return new UpdateException(UpdateErrorKind.NotFound, prefix + "未找到对应的正式发布版本或安装包。");
            if (statusCode == 403) return new UpdateException(UpdateErrorKind.Network, prefix + "访问被拒绝，请检查网络或代理设置。");
            if (statusCode >= 500) return new UpdateException(UpdateErrorKind.Network, prefix + "更新服务器暂时不可用（HTTP " + statusCode + "）。");
            return new UpdateException(UpdateErrorKind.Network, prefix + "下载失败（HTTP " + statusCode + "）。");
        }

        private static UpdateException MapWebException(WebException ex, string context)
        {
            if (ex == null) return new UpdateException(UpdateErrorKind.Network, context + "：网络请求失败。");
            HttpWebResponse resp = ex.Response as HttpWebResponse;
            if (resp != null)
            {
                string remaining = "";
                try { remaining = resp.Headers["X-RateLimit-Remaining"] ?? ""; } catch { }
                int code = (int)resp.StatusCode;
                try { resp.Close(); } catch { }
                return ErrorForHttpFailure(code, remaining, context);
            }
            if (ex.Status == WebExceptionStatus.Timeout)
                return new UpdateException(UpdateErrorKind.Timeout, context + "：连接超时，请检查网络后重试。", ex);
            if (ex.Status == WebExceptionStatus.RequestCanceled)
                return new UpdateException(UpdateErrorKind.Timeout, context + "：请求已取消。", ex);
            return new UpdateException(UpdateErrorKind.Network, context + "：无法访问 GitHub，请检查网络或代理设置。", ex);
        }

        private static string ReadAllText(HttpWebRequest req, string context, int maxBytes)
        {
            try
            {
                using (WebResponse resp = req.GetResponse())
                using (Stream stream = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    char[] buffer = new char[4096];
                    StringBuilder sb = new StringBuilder();
                    int read;
                    while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sb.Append(buffer, 0, read);
                        if (sb.Length > maxBytes) throw new UpdateException(UpdateErrorKind.InvalidData, context + "：服务器返回内容异常。");
                    }
                    return sb.ToString();
                }
            }
            catch (UpdateException) { throw; }
            catch (WebException ex) { throw MapWebException(ex, context); }
            catch (IOException ex) { throw new UpdateException(UpdateErrorKind.Network, context + "：网络连接中断。", ex); }
            catch (InvalidOperationException ex) { throw new UpdateException(UpdateErrorKind.Network, context + "：网络请求失败。", ex); }
        }

        public static UpdateInfo Check()
        {
            UpdateException apiError = null;
            try
            {
                // Give the API a shorter timeout so a blocked api.github.com does not stall the fallback.
                HttpWebRequest req = CreateRequest(LatestReleaseApi, Math.Min(NetworkTimeoutMs, 10000));
                string json = ReadAllText(req, "检查更新", 256 * 1024);
                return EvaluateLatestRelease(json, AppInfo.Version);
            }
            catch (UpdateException ex) { apiError = ex; }

            UpdateException feedError = null;
            foreach (string feed in ReleaseFeedCandidates)
            {
                try
                {
                    HttpWebRequest req = CreateRequest(feed, FeedTimeoutMs);
                    string xml = ReadAllText(req, "检查更新", 512 * 1024);
                    return EvaluateLatestAtom(xml, AppInfo.Version);
                }
                catch (UpdateException ex) { feedError = ex; }
            }
            string detail = feedError != null ? feedError.Message : (apiError != null ? apiError.Message : "");
            throw new UpdateException(UpdateErrorKind.Network,
                "检查更新：GitHub API 与国内镜像源均无法访问或返回异常，请检查网络后重试。" + (string.IsNullOrEmpty(detail) ? "" : "（" + detail + "）"),
                feedError ?? apiError);
        }

        public static string Download(string version, Action<int> progress)
        {
            List<string> sumRoots = new List<string>();
            sumRoots.Add(DownloadBase);
            List<string> downloadRoots = new List<string>();
            foreach (string mirror in AssetDownloadMirrors)
            {
                string root = JoinRoot(mirror, DownloadBase);
                downloadRoots.Add(root);
                sumRoots.Add(root);
            }
            downloadRoots.Add(DownloadBase);
            return DownloadFromRoots(version, sumRoots.ToArray(), downloadRoots.ToArray(), progress, true);
        }

        internal static string JoinRoot(string prefix, string downloadBase)
        {
            string p = string.IsNullOrEmpty(prefix) ? "" : prefix;
            if (p.Length > 0 && !p.EndsWith("/", StringComparison.Ordinal)) p += "/";
            return p + downloadBase;
        }

        // Internal for offline tests with a local HTTP server. Production callers use Download().
        internal static string DownloadWithRoot(string version, string downloadBase, Action<int> progress)
        {
            string[] roots = new string[] { downloadBase };
            return DownloadFromRoots(version, roots, roots, progress);
        }

        private sealed class SpeedProbe
        {
            public string Url;
            public long Score = -1;
        }

        // Measures each candidate with a short ranged request and returns reachable roots
        // ordered from fastest to slowest. Unreachable/timed-out roots stay at the tail as
        // fallbacks so a transient probe failure does not permanently remove a source.
        internal static string[] RankDownloadRoots(string version, string[] downloadRoots)
        {
            List<string> roots = new List<string>();
            if (downloadRoots != null)
            {
                foreach (string root in downloadRoots)
                {
                    if (string.IsNullOrEmpty(root)) continue;
                    roots.Add(root.EndsWith("/", StringComparison.Ordinal) ? root : root + "/");
                }
            }
            if (roots.Count <= 1) return roots.ToArray();

            string installerName = "ZzuliAutoLogin-v" + version + "-Setup-x64.exe";
            SpeedProbe[] jobs = new SpeedProbe[roots.Count];
            Thread[] threads = new Thread[roots.Count];
            for (int i = 0; i < roots.Count; i++)
            {
                SpeedProbe job = new SpeedProbe();
                job.Url = roots[i] + "v" + version + "/" + installerName;
                jobs[i] = job;
                Thread thread = new Thread(delegate(object state)
                {
                    SpeedProbe current = (SpeedProbe)state;
                    try { current.Score = ProbeSpeed(current.Url); }
                    catch { current.Score = -1; }
                });
                thread.IsBackground = true;
                threads[i] = thread;
                thread.Start(job);
            }

            Stopwatch overall = Stopwatch.StartNew();
            int deadlineMs = ProbeTimeoutMs + 1500;
            for (int i = 0; i < threads.Length; i++)
            {
                int remaining = deadlineMs - (int)overall.ElapsedMilliseconds;
                if (remaining <= 0) break;
                try { threads[i].Join(remaining); } catch { }
            }

            List<int> ranked = new List<int>();
            List<int> fallback = new List<int>();
            for (int i = 0; i < threads.Length; i++)
            {
                if (threads[i].IsAlive)
                {
                    fallback.Add(i);
                }
                else
                {
                    try { threads[i].Join(0); } catch { }
                    if (jobs[i].Score > 0) ranked.Add(i);
                    else fallback.Add(i);
                }
            }
            ranked.Sort(delegate(int a, int b)
            {
                int cmp = jobs[b].Score.CompareTo(jobs[a].Score);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            List<string> ordered = new List<string>();
            foreach (int i in ranked) ordered.Add(roots[i]);
            foreach (int i in fallback) ordered.Add(roots[i]);
            return ordered.ToArray();
        }

        private static long ProbeSpeed(string url)
        {
            try
            {
                HttpWebRequest req = CreateRequest(url, ProbeTimeoutMs);
                req.ReadWriteTimeout = ProbeTimeoutMs;
                req.AddRange(0, ProbeBytes - 1);
                Stopwatch sw = Stopwatch.StartNew();
                using (WebResponse resp = req.GetResponse())
                {
                    HttpWebResponse httpResp = resp as HttpWebResponse;
                    if (httpResp != null &&
                        httpResp.StatusCode != HttpStatusCode.OK &&
                        httpResp.StatusCode != HttpStatusCode.PartialContent)
                        return -1;
                    using (Stream input = resp.GetResponseStream())
                    {
                        byte[] buffer = new byte[16384];
                        int total = 0;
                        int read;
                        while (total < ProbeBytes)
                        {
                            int want = Math.Min(buffer.Length, ProbeBytes - total);
                            read = input.Read(buffer, 0, want);
                            if (read <= 0) break;
                            total += read;
                        }
                        sw.Stop();
                        if (total < 16 * 1024) return -1;
                        return (long)(total * 1000.0 / Math.Max(1, sw.ElapsedMilliseconds));
                    }
                }
            }
            catch
            {
                return -1;
            }
        }

        internal static string DownloadFromRoots(string version, string[] checksumRoots, string[] downloadRoots, Action<int> progress, bool probeDownloadRoots = false)
        {
            string normalized;
            if (!VersionUtil.TryNormalizeStable(version, out normalized) || !string.Equals(normalized, version, StringComparison.Ordinal))
                throw new UpdateException(UpdateErrorKind.InvalidData, "目标版本号格式无效。");

            string installerName = "ZzuliAutoLogin-v" + version + "-Setup-x64.exe";
            string dir = Path.Combine(Path.GetTempPath(), "ZzuliUpdate-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                EnsureFreeSpace(dir);
                string expected = null;
                UpdateException lastSumError = null;
                foreach (string root in (checksumRoots ?? new string[0]))
                {
                    try
                    {
                        string r = root.EndsWith("/", StringComparison.Ordinal) ? root : root + "/";
                        string sumText = ReadAllText(CreateRequest(r + "v" + version + "/SHA256SUMS.txt", FeedTimeoutMs), "读取 SHA256 校验文件", 64 * 1024);
                        string parsed = ParseChecksum(sumText, installerName);
                        if (!string.IsNullOrEmpty(parsed)) { expected = parsed; break; }
                        lastSumError = new UpdateException(UpdateErrorKind.InvalidData, "SHA256SUMS.txt 中没有该版本安装包的校验值。");
                    }
                    catch (UpdateException ex) { lastSumError = ex; }
                }
                if (string.IsNullOrEmpty(expected))
                    throw lastSumError ?? new UpdateException(UpdateErrorKind.InvalidData, "SHA256SUMS.txt 中没有该版本安装包的校验值。");

                string[] rootsToTry = downloadRoots ?? new string[0];
                if (probeDownloadRoots && rootsToTry.Length > 1)
                    rootsToTry = RankDownloadRoots(version, rootsToTry);

                string file = Path.Combine(dir, installerName);
                UpdateException lastDownloadError = null;
                bool downloaded = false;
                for (int rootIndex = 0; rootIndex < rootsToTry.Length; rootIndex++)
                {
                    string root = rootsToTry[rootIndex];
                    if (string.IsNullOrEmpty(root)) continue;
                    try
                    {
                        string r = root.EndsWith("/", StringComparison.Ordinal) ? root : root + "/";
                        try { if (File.Exists(file)) File.Delete(file); } catch { }
                        DownloadFile(r + "v" + version + "/" + installerName, file, progress, rootIndex < rootsToTry.Length - 1);
                        downloaded = true;
                        break;
                    }
                    catch (UpdateException ex)
                    {
                        lastDownloadError = ex;
                        if (ex.Kind == UpdateErrorKind.DiskSpace || ex.Kind == UpdateErrorKind.Permission) throw;
                    }
                }
                if (!downloaded) throw lastDownloadError ?? new UpdateException(UpdateErrorKind.Network, "下载更新失败。");
                string actual = ComputeSha256(file);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateException(UpdateErrorKind.HashMismatch, "安装包 SHA256 校验失败，已拒绝运行。");
                if (!InstallerMatchesVersion(file, version))
                    throw new UpdateException(UpdateErrorKind.InstallerInvalid, "安装包版本与目标版本不一致，已拒绝运行。");
                return file;
            }
            catch (UpdateException)
            {
                CleanupDirectory(dir);
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                CleanupDirectory(dir);
                throw new UpdateException(UpdateErrorKind.Permission, "无法写入临时更新目录，请检查磁盘权限或杀毒软件拦截。", ex);
            }
            catch (IOException ex)
            {
                CleanupDirectory(dir);
                if (IsDiskFull(ex)) throw new UpdateException(UpdateErrorKind.DiskSpace, "磁盘剩余空间不足，无法下载更新。", ex);
                throw new UpdateException(UpdateErrorKind.Network, "下载中断或文件写入失败，请检查网络后重试。", ex);
            }
            catch (Exception ex)
            {
                CleanupDirectory(dir);
                throw new UpdateException(UpdateErrorKind.Unknown, "下载更新失败。", ex);
            }
        }

        private static bool IsDiskFull(IOException ex)
        {
            int code = ex.HResult & 0xFFFF;
            return code == 39 || code == 112 || (ex.Message ?? "").IndexOf("disk", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void EnsureFreeSpace(string dir)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(dir));
                if (string.IsNullOrEmpty(root)) return;
                DriveInfo di = new DriveInfo(root);
                if (di.IsReady && di.AvailableFreeSpace < MinFreeSpaceBytes)
                    throw new UpdateException(UpdateErrorKind.DiskSpace, "磁盘剩余空间不足（至少需要 100 MB）。");
            }
            catch (UpdateException) { throw; }
            catch { }
        }

        private static void DownloadFile(string url, string file, Action<int> progress, bool allowSlowAbort)
        {
            try
            {
                HttpWebRequest req = CreateRequest(url, DownloadTimeoutMs);
                using (WebResponse resp = req.GetResponse())
                using (Stream input = resp.GetResponseStream())
                using (FileStream output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    long total = resp.ContentLength;
                    if (total > 200L * 1024 * 1024)
                        throw new UpdateException(UpdateErrorKind.InvalidData, "安装包体积异常，已拒绝下载。");
                    byte[] buffer = new byte[81920];
                    long received = 0;
                    int lastPct = -1;
                    int read;
                    Stopwatch elapsed = Stopwatch.StartNew();
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        received += read;
                        if (allowSlowAbort && received >= SlowAbortMinBytes && elapsed.ElapsedMilliseconds >= SlowAbortWarmupMs)
                        {
                            long bytesPerSec = received * 1000L / Math.Max(1, elapsed.ElapsedMilliseconds);
                            if (bytesPerSec < MinAbortBytesPerSec)
                                throw new UpdateException(UpdateErrorKind.Timeout, "当前下载源速度过慢，正在尝试其他镜像。");
                        }
                        if (progress != null && total > 0)
                        {
                            int pct = (int)(received * 100L / total);
                            if (pct > 100) pct = 100;
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                try { progress(pct); } catch { }
                            }
                        }
                    }
                    output.Flush();
                    if (total > 0 && received != total)
                        throw new UpdateException(UpdateErrorKind.Network, "安装包下载不完整，请重试。");
                    if (received <= 0)
                        throw new UpdateException(UpdateErrorKind.InvalidData, "下载到的安装包为空。");
                    if (progress != null) { try { progress(100); } catch { } }
                }
            }
            catch (UpdateException) { throw; }
            catch (WebException ex) { throw MapWebException(ex, "下载安装包"); }
            catch (IOException ex)
            {
                if (IsDiskFull(ex)) throw new UpdateException(UpdateErrorKind.DiskSpace, "磁盘剩余空间不足，无法保存安装包。", ex);
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new UpdateException(UpdateErrorKind.Permission, "无法写入临时更新目录，请检查磁盘权限或杀毒软件拦截。", ex);
            }
        }

        internal static string ParseChecksum(string text, string fileName)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(fileName)) return null;
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                string[] parts = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                string hash = parts[0].Trim();
                string name = parts[parts.Length - 1].Trim().TrimStart('*');
                if (!string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!Regex.IsMatch(hash, @"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)) return null;
                return hash;
            }
            return null;
        }

        internal static string ComputeSha256(string file)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(file))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            }
        }

        internal static bool InstallerMatchesVersion(string file, string version)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return false;
                FileVersionInfo vi = FileVersionInfo.GetVersionInfo(file);
                bool fileOk = VersionUtil.StampMatches(vi.FileVersion, version);
                bool productOk = VersionUtil.StampMatches(vi.ProductVersion, version);
                // Inno Setup writes both ProductVersion and FileVersion from VersionInfo directives.
                // Require both when ProductVersion is present; refuse mismatched metadata.
                return fileOk && (string.IsNullOrEmpty(vi.ProductVersion) || productOk);
            }
            catch { return false; }
        }

        internal static void CleanupDirectory(string dir)
        {
            try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
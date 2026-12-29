using System;
using System.IO;
using System.Net;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    internal static class UpdateClient
    {
        private const string Repo = "https://github.com/moaiCode/zzuli-autologin/releases/download/";
        private sealed class Client : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                WebRequest request = base.GetWebRequest(address);
                request.Timeout = 30000;
                HttpWebRequest http = request as HttpWebRequest;
                if (http != null) http.ReadWriteTimeout = 30000;
                return request;
            }
        }
        private static Client Open()
        {
            Client c = new Client();
            c.Headers[HttpRequestHeader.UserAgent] = "ZzuliAutoLogin/" + AppInfo.Version;
            return c;
        }
        public static string Check()
        {
            using (Client c = Open())
            {
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    c.DownloadString("https://api.github.com/repos/moaiCode/zzuli-autologin/releases/latest"));
                Version remote, local;
                string tag = Convert.ToString(data["tag_name"]);
                if (!Version.TryParse(tag.TrimStart('v'), out remote) || !Version.TryParse(AppInfo.Version, out local))
                    throw new FormatException("Invalid version");
                if (remote <= local || remote.Build < 0 || remote.Revision >= 0) return null;
                return remote.ToString();
            }
        }
        public static string Download(string version)
        {
            Version v;
            if (!Version.TryParse(version, out v) || v.Build < 0 || v.Revision >= 0 || v.ToString() != version)
                throw new FormatException("Invalid version");
            string name = "ZzuliAutoLogin-v" + version + "-Setup-x64.exe";
            string root = Repo + "v" + version + "/";
            string dir = Path.Combine(Path.GetTempPath(), "ZzuliUpdate-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, name);
            try
            {
                using (Client c = Open())
                {
                    string expected = c.DownloadString(root + "SHA256SUMS.txt").Trim().Split(new char[] {' ', '\t', '\r', '\n'}, StringSplitOptions.RemoveEmptyEntries)[0];
                    c.DownloadFile(root + name, file);
                    using (SHA256 sha = SHA256.Create())
                    using (FileStream stream = File.OpenRead(file))
                    {
                        string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Installer hash mismatch");
                    }
                }
                return file;
            }
            catch { try { Directory.Delete(dir, true); } catch { } throw; }
        }
    }
}

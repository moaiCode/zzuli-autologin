using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace ZzuliApp
{
    // Offline tests only: synthetic credentials, no network, no registry or config file writes.
    internal static class SmokeTests
    {
        private static void Require(bool condition, string name)
        {
            if (!condition) throw new Exception("FAIL: " + name);
            Console.WriteLine("PASS: " + name);
        }

        public static int Main()
        {
            try
            {
                const string sample = "TEST_ONLY_Dpapi_9!_example";
                AppConfig c = new AppConfig { username = "test-user", password = sample };
                string json = c.SerializeForDisk();
                Dictionary<string, object> fields = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                Require(!fields.ContainsKey("password") && !json.Contains(sample), "no cleartext password field");
                Require(!string.IsNullOrEmpty(fields["passwordProtected"] as string), "DPAPI ciphertext present");
                bool legacy;
                AppConfig back = AppConfig.DeserializeForDisk(json, out legacy);
                Require(!legacy && back.password == sample && back.username == c.username, "DPAPI round trip");
                fields.Remove("passwordProtected");
                fields["password"] = sample;
                AppConfig old = AppConfig.DeserializeForDisk(new JavaScriptSerializer().Serialize(fields), out legacy);
                Require(legacy && old.password == sample && !old.SerializeForDisk().Contains(sample), "legacy migration");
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
                Console.WriteLine("All offline smoke tests passed.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }
}

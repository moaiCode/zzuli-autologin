using System;
using System.Collections.Generic;

namespace ZzuliApp
{
    // Test helper compiled with the real application sources. It creates and verifies
    // a synthetic local-only config (never real credentials/network endpoints) for install tests.
    internal static class ConfigFixture
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length >= 3 && args[0] == "check-installer")
                {
                    return UpdateClient.InstallerMatchesVersion(args[1], args[2]) ? 0 : 3;
                }
                if (args.Length >= 1 && args[0] == "verify")
                {
                    AppConfig c = AppConfig.LoadStrict();
                    if (c == null) return 2;
                    bool ok = c.username == "test-user"
                        && c.password == "TEST_ONLY_123"
                        && c.keepAlive
                        && c.autoStart
                        && !c.autoCheckUpdates
                        && !c.autoInstallUpdates
                        && c.theme == "light"
                        && c.portal == "http://127.0.0.1:9";
                    return ok ? 0 : 3;
                }
                if (args.Length >= 1 && args[0] == "create")
                {
                    AppConfig cfg = new AppConfig
                    {
                        username = "test-user",
                        password = "TEST_ONLY_123",
                        keepAlive = true,
                        autoStart = true,
                        autoCheckUpdates = false,
                        autoInstallUpdates = false,
                        theme = "light",
                        portal = "http://127.0.0.1:9",
                        portalApi = "http://127.0.0.1:9",
                        portalWired = "http://127.0.0.1:9",
                        portalWiredApi = "http://127.0.0.1:9",
                        probeUrls = new List<string>(new string[] { "http://127.0.0.1:9/generate_204" }),
                        checkIntervalSec = 3600,
                        wifiRetryIntervalSec = 3600,
                        probeTimeoutMs = 1000,
                        loginRetry = 1,
                        loginRetryDelayMs = 10,
                        nightRetryIntervalSec = 3600,
                        reconnectBackoffSec = new int[] { 1 }
                    };
                    string error;
                    return cfg.TrySave(out error) ? 0 : 1;
                }
                return 5;
            }
            catch { return 4; }
        }
    }
}
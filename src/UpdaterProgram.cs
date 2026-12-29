using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ZzuliApp
{
    // Independent, short-lived update helper. It is copied to a temp directory by the main
    // application, exits after one update, and never stays resident in the background.
    internal static class UpdaterProgram
    {
        private static readonly object logGate = new object();
        private static string logPath = "";
        private static string installerPath = "";
        private static string targetVersion = "";
        private static string appDir = "";
        private static string mainExe = "";
        private static string lockPath = "";
        private static string resultPath = "";
        private static string journalPath = "";
        private static string exeDir = "";
        private static string backupDir = "";
        private static string backupMain = "";
        private static string backupUpdater = "";
        private static string oldVersion = "";
        private static int waitPid = 0;
        private static string watchdogTask = "ZzuliAutoLoginWatchdog";
        private static Process newProcess = null;
        private static Dictionary<string, string> argsMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [STAThread]
        private static int Main(string[] arguments)
        {
            InitializeDefaults(arguments);
            try
            {
                ParseArguments(arguments);
                Logger("update helper started; target=v" + targetVersion + "; appDir=" + appDir);
                ValidateInputs();

                UpdateLock.Write(lockPath, Process.GetCurrentProcess().Id);
                TryDelete(resultPath);
                WriteJournal();
                Logger("update helper lock acquired; pid=" + Process.GetCurrentProcess().Id);

                StopWatchdog();
                WaitForOldMain();
                BackupCurrent();
                RunInstaller();
                VerifyInstalledFiles();

                UpdateLock.Delete(lockPath);
                TryDelete(journalPath);

                StartAndVerifyNew();
                Logger("update completed successfully: v" + targetVersion);
                CleanupTempDirectory();
                return 0;
            }
            catch (Exception ex)
            {
                Logger("UPDATE FAILED: " + ex.GetType().Name + ": " + ex.Message);
                Rollback(ex);
                return 1;
            }
        }

        private static void InitializeDefaults(string[] arguments)
        {
            try { exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); } catch { exeDir = ""; }
            if (string.IsNullOrEmpty(exeDir)) exeDir = Path.GetTempPath();
            string appData = "";
            try { appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZzuliAutoLogin"); } catch { }
            logPath = string.IsNullOrEmpty(appData) ? Path.Combine(exeDir, "update.log") : Path.Combine(appData, "update.log");
            lockPath = string.IsNullOrEmpty(appData) ? "" : Path.Combine(appData, "update.lock");
            resultPath = string.IsNullOrEmpty(appData) ? "" : Path.Combine(appData, "update-result.txt");
            journalPath = string.IsNullOrEmpty(appData) ? "" : Path.Combine(appData, "update.journal");
        }

        private static void ParseArguments(string[] arguments)
        {
            for (int i = 0; i < arguments.Length; i++)
            {
                string a = arguments[i];
                if (!a.StartsWith("--", StringComparison.Ordinal)) continue;
                if (i + 1 >= arguments.Length) throw new Exception("更新参数不完整：" + a);
                argsMap[a.Substring(2)] = arguments[++i];
            }
            installerPath = GetArg("installer");
            targetVersion = GetArg("target-version");
            appDir = GetArg("app-dir");
            mainExe = GetArg("main-exe");
            string pidText = GetArg("wait-pid");
            if (!int.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out waitPid) || waitPid < 0)
                throw new Exception("旧进程 PID 无效。");
            if (!string.IsNullOrEmpty(GetArg("log"))) logPath = GetArg("log");
            if (!string.IsNullOrEmpty(GetArg("lock"))) lockPath = GetArg("lock");
            if (!string.IsNullOrEmpty(GetArg("result"))) resultPath = GetArg("result");
            if (!string.IsNullOrEmpty(GetArg("journal"))) journalPath = GetArg("journal");
            string taskArg = GetArg("watchdog-task");
            if (taskArg.Length > 0 && Regex.IsMatch(taskArg, @"^[A-Za-z0-9_.-]+$")) watchdogTask = taskArg;
        }

        private static string GetArg(string name)
        {
            string v;
            return argsMap.TryGetValue(name, out v) ? (v ?? "").Trim() : "";
        }

        private static void ValidateInputs()
        {
            if (string.IsNullOrEmpty(installerPath) || !File.Exists(installerPath))
                throw new Exception("找不到已下载的安装包。");
            if (string.IsNullOrEmpty(appDir) || !Directory.Exists(appDir))
                throw new Exception("安装目录不存在：" + appDir);
            if (string.IsNullOrEmpty(mainExe) || !File.Exists(mainExe))
                throw new Exception("找不到当前主程序：" + mainExe);
            if (string.IsNullOrEmpty(targetVersion) || !Regex.IsMatch(targetVersion, @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$"))
                throw new Exception("目标版本号无效。");
            if (!InstallerMatchesVersion(installerPath, targetVersion))
                throw new Exception("安装包版本校验失败（需要 v" + targetVersion + "）。");
            if (string.IsNullOrEmpty(lockPath) || string.IsNullOrEmpty(resultPath))
                throw new Exception("更新锁或结果文件路径无效。");
        }

        private static void Logger(string msg)
        {
            try
            {
                lock (logGate)
                {
                    string dir = Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.AppendAllText(logPath, "[" + DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + "] [updater] " + (msg ?? "") + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }

        private static void TryDelete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void WriteJournal()
        {
            if (string.IsNullOrEmpty(journalPath)) return;
            try
            {
                string dir = Path.GetDirectoryName(journalPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string text = "version=" + targetVersion + "\r\n" +
                              "appDir=" + appDir + "\r\n" +
                              "mainExe=" + mainExe + "\r\n" +
                              "backupMain=" + backupMain + "\r\n" +
                              "backupDir=" + backupDir + "\r\n";
                File.WriteAllText(journalPath, text, new UTF8Encoding(false));
            }
            catch { }
        }

        private static void StopWatchdog()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Delete /F /TN \"" + watchdogTask + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(psi))
                {
                    if (p != null && !p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch { }
                        Logger("watchdog delete timed out");
                    }
                }
            }
            catch (Exception ex) { Logger("watchdog delete failed: " + ex.GetType().Name); }
        }

        private static void WaitForOldMain()
        {
            if (waitPid <= 0) return;
            Process old = null;
            try { old = Process.GetProcessById(waitPid); }
            catch (ArgumentException) { return; }
            using (old)
            {
                if (old == null || old.HasExited) return;
                Logger("waiting for old main pid=" + waitPid + " to exit");
                if (old.WaitForExit(20000)) return;
                string expected = "";
                string actual = "";
                try { expected = Path.GetFullPath(mainExe); } catch { }
                try { actual = Path.GetFullPath(old.MainModule.FileName); } catch { }
                if (expected.Length == 0 || !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("旧程序未能在规定时间内退出，已中止更新。");
                Logger("old main did not exit; terminating verified instance pid=" + waitPid);
                try { old.Kill(); } catch { }
                if (!old.WaitForExit(5000))
                    throw new Exception("旧程序无法退出，已中止更新。");
            }
        }

        private static void BackupCurrent()
        {
            backupDir = Path.Combine(exeDir, "backup");
            try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); } catch { }
            Directory.CreateDirectory(backupDir);
            backupMain = Path.Combine(backupDir, "ZzuliAutoLogin.exe");
            CopyVerified(mainExe, backupMain);
            string installedUpdater = Path.Combine(appDir, "ZzuliUpdater.exe");
            if (File.Exists(installedUpdater))
            {
                backupUpdater = Path.Combine(backupDir, "ZzuliUpdater.exe");
                try { CopyVerified(installedUpdater, backupUpdater); }
                catch (Exception ex) { Logger("updater backup warning: " + ex.Message); backupUpdater = ""; }
            }
            try { oldVersion = FileVersionInfo.GetVersionInfo(mainExe).ProductVersion ?? ""; } catch { }
            Logger("backup created; oldVersion=" + oldVersion);
            WriteJournal();
        }

        private static void CopyVerified(string source, string dest)
        {
            File.Copy(source, dest, true);
            if (!File.Exists(dest) || new FileInfo(dest).Length != new FileInfo(source).Length)
                throw new Exception("备份文件不完整：" + Path.GetFileName(source));
            string h1 = Sha256(source);
            string h2 = Sha256(dest);
            if (!string.Equals(h1, h2, StringComparison.OrdinalIgnoreCase))
                throw new Exception("备份校验失败：" + Path.GetFileName(source));
        }

        private static string Sha256(string file)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream fs = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        private static void RunInstaller()
        {
            string installerLog = Path.Combine(exeDir, "installer.log");
            string args = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR=\"" + appDir + "\" /LOG=\"" + installerLog + "\"";
            Logger("running installer silently; log=" + installerLog);
            ProcessStartInfo psi = new ProcessStartInfo(installerPath, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = exeDir;
            using (Process p = Process.Start(psi))
            {
                if (p == null) throw new Exception("无法启动安装程序。");
                if (!p.WaitForExit(300000))
                {
                    try { p.Kill(); } catch { }
                    throw new Exception("安装程序执行超时。");
                }
                int code = p.ExitCode;
                Logger("installer exit code=" + code);
                if (code != 0)
                    throw new Exception("安装程序执行失败（退出码 " + code + "）。");
            }
        }

        private static void VerifyInstalledFiles()
        {
            if (!File.Exists(mainExe)) throw new Exception("安装完成后未找到主程序。");
            if (!InstallerMatchesVersion(mainExe, targetVersion))
                throw new Exception("安装后的主程序版本不是 v" + targetVersion + "。");
            string installedUpdater = Path.Combine(appDir, "ZzuliUpdater.exe");
            if (!File.Exists(installedUpdater))
                throw new Exception("安装完成后未找到更新程序。");
            if (!InstallerMatchesVersion(installedUpdater, targetVersion))
                throw new Exception("安装后的更新程序版本不是 v" + targetVersion + "。");
        }

        private static void StartAndVerifyNew()
        {
            Logger("starting new version");
            ProcessStartInfo psi = new ProcessStartInfo(mainExe);
            psi.UseShellExecute = false;
            psi.WorkingDirectory = appDir;
            newProcess = Process.Start(psi);
            if (newProcess == null) throw new Exception("无法启动新版本主程序。");
            Thread.Sleep(4500);
            if (newProcess.HasExited)
                throw new Exception("新版本启动后立即退出（退出码 " + newProcess.ExitCode + "）。");
            try
            {
                if (!InstallerMatchesVersion(mainExe, targetVersion))
                    throw new Exception("启动期间主程序版本发生变化。");
            }
            catch (Exception)
            {
                try { if (!newProcess.HasExited) newProcess.Kill(); } catch { }
                throw;
            }
        }

        private static void Rollback(Exception cause)
        {
            string reason = cause == null ? "未知错误" : (cause.Message ?? "未知错误");
            if (newProcess != null)
            {
                try
                {
                    if (!newProcess.HasExited)
                    {
                        newProcess.Kill();
                        newProcess.WaitForExit(5000);
                    }
                }
                catch { }
                newProcess = null;
            }

            try { StopWatchdog(); } catch { }
            bool restored = false;
            try
            {
                if (!string.IsNullOrEmpty(backupDir) && File.Exists(backupMain) && !string.IsNullOrEmpty(mainExe))
                {
                    Directory.CreateDirectory(appDir);
                    File.Copy(backupMain, mainExe, true);
                    restored = File.Exists(mainExe);
                    string installedUpdater = Path.Combine(appDir, "ZzuliUpdater.exe");
                    if (!string.IsNullOrEmpty(backupUpdater) && File.Exists(backupUpdater) && !string.Equals(Path.GetFullPath(backupUpdater), Path.GetFullPath(installedUpdater), StringComparison.OrdinalIgnoreCase))
                        File.Copy(backupUpdater, installedUpdater, true);
                }
                else if (!string.IsNullOrEmpty(mainExe) && File.Exists(mainExe))
                {
                    restored = true;
                }
            }
            catch (Exception ex) { Logger("rollback restore failed: " + ex.GetType().Name + ": " + ex.Message); }

            UpdateLock.Delete(lockPath);
            TryDelete(journalPath);

            if (!string.IsNullOrEmpty(resultPath))
            {
                try
                {
                    string dir = Path.GetDirectoryName(resultPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(resultPath, "更新失败，已恢复旧版本：" + reason, new UTF8Encoding(false));
                }
                catch { }
            }

            bool oldAlive = IsProcessAlive(waitPid);
            bool restarted = false;
            if (restored && !oldAlive)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(mainExe);
                    psi.UseShellExecute = false;
                    psi.WorkingDirectory = appDir;
                    Process restart = Process.Start(psi);
                    Thread.Sleep(4000);
                    restarted = restart != null && !restart.HasExited;
                    if (restart != null && restart.HasExited)
                        Logger("rollback restart exited early with code " + restart.ExitCode);
                }
                catch (Exception ex) { Logger("rollback restart failed: " + ex.GetType().Name); }
            }
            else if (oldAlive)
            {
                restarted = true;
                Logger("old main is still alive; skipped duplicate restart");
            }

            Logger("rollback result: restored=" + restored + "; oldAlive=" + oldAlive + "; restarted=" + restarted);
            if (!restored || !restarted)
            {
                try
                {
                    MessageBox.Show("更新失败，且自动恢复旧版本未完全成功。\n\n" + reason + "\n\n请重新运行已安装的 ZzuliAutoLogin 或重新下载官方安装包。",
                        "ZzuliAutoLogin 更新失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            }
            CleanupTempDirectory();
        }

        private static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using (Process p = Process.GetProcessById(pid)) return !p.HasExited;
            }
            catch { return false; }
        }

        private static void CleanupTempDirectory()
        {
            try
            {
                if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
                if (File.Exists(installerPath)) File.Delete(installerPath);
                string installLog = Path.Combine(exeDir, "installer.log");
                if (File.Exists(installLog)) File.Delete(installLog);
            }
            catch { }
            try
            {
                string temp = Path.GetFullPath(Path.GetTempPath());
                string dir = Path.GetFullPath(exeDir);
                if (!dir.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return;
                string cmd = "/c ping -n 2 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\"";
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmd);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = temp;
                Process.Start(psi);
            }
            catch { }
        }

        private static bool InstallerMatchesVersion(string file, string version)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return false;
                FileVersionInfo vi = FileVersionInfo.GetVersionInfo(file);
                bool fileOk = StampMatches(vi.FileVersion, version);
                bool productOk = StampMatches(vi.ProductVersion, version);
                return fileOk && (string.IsNullOrEmpty(vi.ProductVersion) || productOk);
            }
            catch { return false; }
        }

        private static bool StampMatches(string stamp, string version)
        {
            if (string.IsNullOrEmpty(stamp) || string.IsNullOrEmpty(version)) return false;
            Match m = Regex.Match(stamp.Trim(), @"^(\d+)\.(\d+)\.(\d+)(?:\.0)?$", RegexOptions.CultureInvariant);
            if (!m.Success) return false;
            string wanted;
            Match w = Regex.Match(version.Trim(), @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$", RegexOptions.CultureInvariant);
            if (!w.Success) return false;
            wanted = int.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "." +
                     int.Parse(w.Groups[2].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "." +
                     int.Parse(w.Groups[3].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            string foundNorm = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "." +
                               int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "." +
                               int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            return string.Equals(foundNorm, wanted, StringComparison.Ordinal);
        }
    }
}
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class NativeAccountSwitch
{
    internal static readonly string MainHome = ResolveMainHome();
    private static readonly string SavedDefault = Path.Combine(SharedWorkspace.SettingsDirectory, "original-account");
    private static readonly string DetachedLogin = Path.Combine(SharedWorkspace.SettingsDirectory, "detached-login.sha256");
    private static readonly string RecoveryFile = Path.Combine(SharedWorkspace.SettingsDirectory, "previous-login.dpapi");

    internal static string LoginHome(AccountProfile profile)
    {
        string saved = SavedHome(profile);
        Cache native = Cache.Load(MainHome);
        if (profile.DirectoryPath == null && !File.Exists(CachePath(saved)))
            return native == null || ActiveProfileId() == profile.Id ? MainHome : saved;

        Cache slot = Cache.Load(saved);
        return native != null && slot != null && native.Identity == slot.Identity ? MainHome : saved;
    }

    internal static bool IsSignedIn(AccountProfile profile)
    {
        return Cache.Load(LoginHome(profile)) != null;
    }

    // Keep a login stable from the account check through the end of each CLI operation.
    // A shared file handle works across switcher instances and across async continuations.
    internal static FileStream UseLogin(AccountProfile profile, string loginHome)
    {
        return WithAccountLock(() =>
        {
            if (!AccountProfile.Load().Any(item => item.Id == profile.Id))
                throw new InvalidOperationException("该账号已被移除，请重新打开切换器。");
            if (!string.Equals(loginHome, LoginHome(profile), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("此对话使用的登录位置已变化。请先切回对话开始时的账号。");
            return OpenUsageFile(loginHome, FileShare.ReadWrite);
        }, 2000);
    }

    private static FileStream OpenUsageFile(string loginHome, FileShare share)
    {
        Directory.CreateDirectory(SharedWorkspace.SettingsDirectory);
        string key = IdentityDigest(Path.GetFullPath(loginHome).TrimEnd('\\', '/').ToUpperInvariant())
            .Replace('/', '_').Replace('+', '-');
        return File.Open(Path.Combine(SharedWorkspace.SettingsDirectory, key + ".lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, share);
    }

    // Call only under WithAccountLock, which prevents new readers during the operation.
    private static void RequireIdle(string loginHome)
    {
        try { using (OpenUsageFile(loginHome, FileShare.None)) { } }
        catch (IOException error)
        {
            throw new InvalidOperationException("账号正由任务或查询使用，请等本轮结束后重试。", error);
        }
    }

    internal static string ActiveProfileId()
    {
        Cache native = Cache.Load(MainHome);
        if (native == null)
            return null;
        var profiles = AccountProfile.Load().ToArray();
        string match = profiles.Where(profile =>
        {
            Cache saved = Cache.Load(SavedHome(profile));
            return saved != null && saved.Identity == native.Identity;
        }).Select(profile => profile.Id).FirstOrDefault();
        if (match == null && !File.Exists(CachePath(SavedDefault)) &&
            profiles.Any(profile => profile.Id == "default") && !IsDetached(native))
            return "default";
        return match;
    }

    internal static void OpenEnrollment(AccountProfile selected, string project)
    {
        WithAccountLock(() =>
        {
            if (selected.DirectoryPath == null || !AccountProfile.Load().Any(item => item.Id == selected.Id))
                throw new InvalidOperationException("该账号已被移除。");
            string home = SavedHome(selected);
            RequireIdle(home);
            if (File.Exists(CachePath(home)))
                throw new InvalidOperationException("该账号已完成登录，请重新选择账号。");
            DesktopLaunch.Open(selected.DirectoryPath, project);
        });
    }

    internal static void Open(AccountProfile selected, IProgress<string> progress, Func<string, bool> confirmEndProcess)
    {
        WithAccountLock(() =>
        {
            var saved = AccountProfile.Load().ToDictionary(profile => profile.Id, SavedHome);
            string targetHome;
            if (!saved.TryGetValue(selected.Id, out targetHome))
                throw new InvalidOperationException("该账号已被移除。");
            Cache native = Cache.Load(MainHome);
            Cache target = Cache.Load(targetHome);
            if (selected.Id == "default" && target == null && native != null && ActiveProfileId() == selected.Id)
                target = native;
            if (target == null || (native == null && File.Exists(CachePath(MainHome))))
                throw new InvalidOperationException("找不到可用的 Codex 登录缓存。请先登录该账号。");

            if (native == null || native.Identity != target.Identity)
            {
                RequireIdle(MainHome);
                RequireIdle(targetHome);
                if (selected.DirectoryPath != null)
                {
                    QuitDesktop(Path.Combine(selected.DirectoryPath, "electron"), selected.Name + "的旧独立 Codex",
                        progress, confirmEndProcess);
                }
                QuitDesktop(null, "原会话 Codex", progress, confirmEndProcess);
                progress.Report("正在载入 " + selected.Name + " 的登录…");
                TransferAndLaunch(MainHome, saved, selected.Id, RecoveryFile, DesktopLaunch.OpenOriginal);
                return;
            }
            DesktopLaunch.OpenOriginal();
        });
    }

    internal static void Forget(AccountProfile selected)
    {
        WithAccountLock(() =>
        {
            var profile = AccountProfile.Load().FirstOrDefault(item => item.Id == selected.Id);
            if (profile == null)
                throw new InvalidOperationException("该账号已被移除。");
            if (profile.DirectoryPath != null && (File.GetAttributes(profile.DirectoryPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("这个账号的目录是链接，无法安全移除。");
            string saved = SavedHome(profile);
            RequireIdle(saved);
            bool usesMainHome = string.Equals(saved, MainHome.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            if (Directory.Exists(saved) && (File.GetAttributes(saved) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("这个账号的登录目录是链接，无法安全移除。");

            if (profile.DirectoryPath != null)
            {
                string isolated = Path.Combine(profile.DirectoryPath, "electron");
                if (Directory.Exists(isolated) && DesktopProcesses(isolated).Length > 0)
                    throw new InvalidOperationException("请先在这个账号的独立 Codex 窗口按 Ctrl+Q 完全退出，再移除账号。");
            }

            Cache native = Cache.Load(MainHome);
            Cache slot = Cache.Load(saved);
            bool isCurrent = native != null && (usesMainHome || ActiveProfileId() == profile.Id);
            if (isCurrent)
            {
                RequireIdle(MainHome);
                slot = native;
            }
            profile.RemoveFromList(() =>
            {
                if (slot != null)
                    Cache.RemoveMatchingRecovery(RecoveryFile, slot.Identity);
                if (isCurrent)
                    SharedWorkspace.SaveSetting(DetachedLogin, IdentityDigest(native.Identity));
                if (!usesMainHome && Directory.Exists(saved))
                    File.Delete(CachePath(saved));
            });
        });
    }

    internal static void WithAccountLock(Action action)
    {
        WithAccountLock(() => { action(); return true; });
    }

    internal static T WithAccountLock<T>(Func<T> action, int waitMilliseconds = 0)
    {
        using (var mutex = new Mutex(false, @"Local\CodexAccountSwitcher.NativeLogin"))
        {
            bool acquired;
            try { acquired = mutex.WaitOne(waitMilliseconds); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
                throw new InvalidOperationException("另一项账号操作正在进行，请稍后重试。");

            try { return action(); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    internal static void TransferAndLaunch(string main, IDictionary<string, string> saved, string targetId,
        string recoveryFile, Action launch)
    {
        Cache native = Cache.Load(main);
        Cache target = Cache.Load(saved[targetId]);
        if (target == null || (native == null && File.Exists(CachePath(main))))
            throw new InvalidOperationException("找不到可用的 Codex 登录缓存。");
        if (native != null && native.Identity == target.Identity)
        {
            launch();
            return;
        }

        if (native != null)
        {
            var matches = saved.Values.Where(path =>
            {
                Cache cached = Cache.Load(path);
                return cached != null && cached.Identity == native.Identity;
            }).ToArray();
            bool wasDetached = IsDetached(native);
            string original;
            if (matches.Length == 1)
                native.Save(matches[0]);
            else if (matches.Length == 0 && !wasDetached && saved.TryGetValue("default", out original) &&
                !File.Exists(CachePath(original)))
                native.Save(original);
            else if (matches.Length != 0 || !wasDetached)
                throw new InvalidOperationException("目前 Codex 的登录身份无法匹配到唯一槽位，请核对账号列表。");

            if (matches.Length != 0 || !wasDetached)
                native.SaveRecoveryCopy(recoveryFile);
        }

        bool replacedLogin = false;
        try
        {
            target.Save(main);
            replacedLogin = true;
            Cache verified = Cache.Load(main);
            if (verified == null || verified.Identity != target.Identity)
                throw new InvalidOperationException("原会话的登录与目标账号不一致。");
            launch();
        }
        catch (Exception switchError)
        {
            if (!replacedLogin)
                throw;
            try
            {
                if (native == null)
                    File.Delete(CachePath(main));
                else
                    native.Save(main);
            }
            catch (Exception restoreError)
            {
                throw new InvalidOperationException("切换失败，之前的登录状态未能自动恢复。",
                    new AggregateException(switchError, restoreError));
            }
            throw new InvalidOperationException("切换失败，已恢复切换前的登录状态。 " + switchError.Message, switchError);
        }
    }

    private static bool IsDetached(Cache login)
    {
        return File.Exists(DetachedLogin) && File.ReadAllText(DetachedLogin) == IdentityDigest(login.Identity);
    }

    private static string IdentityDigest(string identity)
    {
        using (var sha256 = SHA256.Create())
            return Convert.ToBase64String(sha256.ComputeHash(Encoding.UTF8.GetBytes(identity)));
    }

    private static string SavedHome(AccountProfile profile)
    {
        return profile.DirectoryPath == null ? SavedDefault : Path.Combine(profile.DirectoryPath, "codex-home");
    }

    private static string ResolveMainHome()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string configured = Environment.GetEnvironmentVariable("CODEX_HOME");
        return Path.GetFullPath(Path.Combine(user, string.IsNullOrWhiteSpace(configured) ? ".codex" : configured.Trim()));
    }

    private static string CachePath(string root)
    {
        return Path.Combine(root, "auth.json");
    }

    private static int[] DesktopProcesses(string isolatedDirectory)
    {
        var matches = new List<int>();
        using (var search = new ManagementObjectSearcher(
            "SELECT ProcessId, CommandLine, ExecutablePath FROM Win32_Process WHERE Name='ChatGPT.exe' OR Name='Codex.exe'"))
        using (var results = search.Get())
        {
            foreach (ManagementObject row in results)
            using (row)
            {
                string args = row["CommandLine"] as string ?? "";
                string executable = row["ExecutablePath"] as string ?? "";
                if (!IsCodexDesktop(executable) || string.IsNullOrEmpty(args) ||
                    args.IndexOf(" --type=", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                bool isolated = args.IndexOf("--user-data-dir=", StringComparison.OrdinalIgnoreCase) >= 0;
                bool wanted = isolatedDirectory == null ? !isolated :
                    isolated && args.IndexOf(isolatedDirectory, StringComparison.OrdinalIgnoreCase) >= 0;
                if (wanted)
                    matches.Add(Convert.ToInt32(row["ProcessId"]));
            }
        }
        return matches.ToArray();
    }

    private static bool IsCodexDesktop(string path)
    {
        return path.IndexOf(@"\WindowsApps\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0 &&
            (path.EndsWith(@"\app\ChatGPT.exe", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(@"\app\Codex.exe", StringComparison.OrdinalIgnoreCase));
    }

    private static void QuitDesktop(string isolatedDirectory, string description, IProgress<string> progress,
        Func<string, bool> confirmEndProcess)
    {
        int[] ids = DesktopProcesses(isolatedDirectory);
        if (ids.Length == 0)
            return;

        progress.Report("正在关闭" + description + "…");
        var desktop = new List<Process>();
        try
        {
            foreach (int id in ids)
            {
                try
                {
                    Process process = Process.GetProcessById(id);
                    desktop.Add(process);
                    if (process.Handle != IntPtr.Zero && process.MainWindowHandle != IntPtr.Zero)
                        process.CloseMainWindow();
                }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }
            }
            if (WaitForExit(desktop, isolatedDirectory, TimeSpan.FromSeconds(4)))
                return;

            if (confirmEndProcess(description))
            {
                progress.Report("正在结束" + description + "，退出后会切换登录。");
                EndSelectedDesktop(desktop, isolatedDirectory);
                if (!WaitForExit(desktop, isolatedDirectory, TimeSpan.FromSeconds(8)))
                    throw new InvalidOperationException(description + "仍未退出，登录尚未切换。");
                return;
            }

            ShowExistingWindow(desktop);
            progress.Report(description + "仍在运行。请用「文件 → 退出」或 Ctrl+Q 完全退出，切换器会再打开 Codex。");
            if (!WaitForExit(desktop, isolatedDirectory, TimeSpan.FromSeconds(45)))
                throw new InvalidOperationException(description + "还在运行，登录尚未切换。请完全退出该 Codex，再点切换器中的账号。");
        }
        finally
        {
            foreach (Process process in desktop)
                process.Dispose();
        }
    }

    private static void EndSelectedDesktop(List<Process> desktop, string isolatedDirectory)
    {
        int[] matching = DesktopProcesses(isolatedDirectory);
        foreach (Process process in desktop)
        {
            if (!matching.Contains(process.Id) || process.HasExited)
                continue;
            try { process.Kill(); }
            catch (InvalidOperationException) { if (!process.HasExited) throw; }
        }
    }

    private static void ShowExistingWindow(IEnumerable<Process> desktop)
    {
        foreach (Process process in desktop)
        {
            try
            {
                process.Refresh();
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero)
                    continue;
                ShowWindowAsync(window, 9);
                SetForegroundWindow(window);
                return;
            }
            catch (InvalidOperationException) { }
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    private static bool WaitForExit(List<Process> processes, string isolatedDirectory, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            if (processes.All(process => process.HasExited) && DesktopProcesses(isolatedDirectory).Length == 0)
                return true;
            Thread.Sleep(250);
        } while (elapsed.Elapsed < timeout);
        return false;
    }

    private sealed class Cache
    {
        internal string Identity;
        private string text;

        internal static Cache Load(string root)
        {
            try
            {
                string path = CachePath(root);
                return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static Cache Parse(string value)
        {
            try
            {
                var json = new JavaScriptSerializer();
                var login = json.Deserialize<Login>(value);
                if (login == null || (login.auth_mode != null && login.auth_mode != "chatgpt") ||
                    login.tokens == null || string.IsNullOrWhiteSpace(login.tokens.refresh_token) ||
                    string.IsNullOrWhiteSpace(login.tokens.access_token))
                    return null;
                string[] pieces = (login.tokens.id_token ?? "").Split('.');
                if (pieces.Length != 3 || pieces[1].Length > 32768)
                    return null;
                string encoded = pieces[1].Replace('-', '+').Replace('_', '/');
                encoded = encoded.PadRight(encoded.Length + (4 - encoded.Length % 4) % 4, '=');
                var claims = json.Deserialize<Dictionary<string, object>>(
                    Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
                object issuer, subject;
                if (claims == null || !claims.TryGetValue("iss", out issuer) ||
                    (issuer as string) != "https://auth.openai.com" || !claims.TryGetValue("sub", out subject) ||
                    string.IsNullOrWhiteSpace(subject as string))
                    return null;
                return new Cache { Identity = (subject as string) + "\n" + login.tokens.account_id, text = value };
            }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal void Save(string root)
        {
            Directory.CreateDirectory(root);
            WriteAtomically(CachePath(root), Encoding.UTF8.GetBytes(text));
        }

        internal void SaveRecoveryCopy(string path)
        {
            byte[] plaintext = Encoding.UTF8.GetBytes(text);
            try
            {
                WriteAtomically(path, ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser));
            }
            finally { Array.Clear(plaintext, 0, plaintext.Length); }
        }

        internal static void RemoveMatchingRecovery(string path, string identity)
        {
            if (!File.Exists(path))
                return;
            byte[] plaintext;
            try { plaintext = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { return; }
            try
            {
                var previous = Parse(Encoding.UTF8.GetString(plaintext));
                if (previous != null && previous.Identity == identity)
                    File.Delete(path);
            }
            finally { Array.Clear(plaintext, 0, plaintext.Length); }
        }

        private static void WriteAtomically(string path, byte[] bytes)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path), ".account-switch-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
    }

    public sealed class Login
    {
        public string auth_mode { get; set; }
        public Tokens tokens { get; set; }
    }

    public sealed class Tokens
    {
        public string account_id { get; set; }
        public string id_token { get; set; }
        public string access_token { get; set; }
        public string refresh_token { get; set; }
    }
}

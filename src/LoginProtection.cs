using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal static partial class NativeAccountSwitch
{
    private static bool IsMain(string root)
    {
        return string.Equals(Path.GetFullPath(root).TrimEnd('\\', '/'), MainHome.TrimEnd('\\', '/'),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string ProtectedPath(string root)
    {
        return Path.Combine(root, "auth.json.dpapi");
    }

    private static bool HasCache(string root)
    {
        return File.Exists(CachePath(root)) || (!IsMain(root) && File.Exists(ProtectedPath(root)));
    }

    internal static bool HasSavedLogin(AccountProfile profile)
    {
        return HasCache(SavedHome(profile));
    }

    private static void CheckSlot(AccountProfile profile)
    {
        string home = SavedHome(profile);
        if (IsMain(home))
            throw new InvalidOperationException("该目录正由 Codex 桌面端使用。");
        foreach (string path in new[] { SharedWorkspace.SettingsDirectory,
            Path.Combine(SharedWorkspace.SettingsDirectory, "profiles"), profile.DirectoryPath, home,
            CachePath(home), ProtectedPath(home) })
        {
            if (path != null && (File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("登录路径包含链接，已停止操作。");
        }
    }

    private static void CheckIndependentWindow(AccountProfile profile)
    {
        if (profile.DirectoryPath == null)
            return;
        string isolated = Path.Combine(profile.DirectoryPath, "electron");
        if (Directory.Exists(isolated) && DesktopProcesses(isolated).Length > 0)
            throw new InvalidOperationException("请先在「" + profile.Name + "」的独立登录窗口按 Ctrl+Q 退出后再试。");
    }

    internal static int ProtectSavedLogins()
    {
        return WithAccountLock(() =>
        {
            var slots = AccountProfile.Load().Where(p => File.Exists(CachePath(SavedHome(p)))).ToList();
            foreach (var profile in slots)
            {
                CheckSlot(profile);
                RequireIdle(SavedHome(profile));
                CheckIndependentWindow(profile);
                if (Cache.Load(SavedHome(profile)) == null)
                    throw new InvalidOperationException("请先为「" + profile.Name + "」重新登录。");
            }
            foreach (var profile in slots)
                Cache.Seal(SavedHome(profile));
            return slots.Count;
        });
    }

    // Only the official CLI needs auth.json. The final concurrent reader seals any refreshed login.
    private sealed class LoginLease : IDisposable
    {
        private FileStream handle;
        private readonly string home;
        private readonly bool encrypted;

        internal LoginLease(string root)
        {
            home = root;
            handle = OpenUsageFile(root, FileShare.ReadWrite);
            try
            {
                encrypted = !IsMain(root) && File.Exists(ProtectedPath(root));
                if (encrypted && !File.Exists(CachePath(root)))
                    Cache.ReadProtected(root).Save(root);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            FileStream current = Interlocked.Exchange(ref handle, null);
            if (current == null)
                return;
            current.Dispose();
            if (!encrypted)
                return;

            FileStream exclusive;
            try { exclusive = OpenUsageFile(home, FileShare.None); }
            catch (IOException error)
            {
                if ((error.HResult & 0xffff) == 32)
                    return;
                throw;
            }
            using (exclusive)
            {
                if (File.Exists(CachePath(home)) && File.Exists(ProtectedPath(home)))
                    Cache.Seal(home);
            }
        }
    }

    internal static void CompleteRelogin(AccountProfile selected, string staging, IProgress<string> progress,
        Func<string, bool> confirmEndProcess)
    {
        WithAccountLock(() =>
        {
            var profile = AccountProfile.Load().SingleOrDefault(item => item.Id == selected.Id);
            if (profile == null)
                throw new InvalidOperationException("该账号已被移除。");
            CheckSlot(profile);
            CheckIndependentWindow(profile);
            string home = SavedHome(profile);
            RequireIdle(home);
            Cache incoming = Cache.Load(staging);
            if (incoming == null)
                throw new InvalidOperationException("没有读取到有效的 ChatGPT 登录。");
            Cache previous = Cache.Load(home);
            if (previous == null && HasCache(home))
                throw new InvalidOperationException("无法核对原登录，请保留原槽位并单独添加账号。");
            bool active = ActiveProfileId() == profile.Id;
            if (active)
                previous = Cache.Load(MainHome);
            if (previous != null && previous.Identity != incoming.Identity)
                throw new InvalidOperationException("登录账号或工作区与所选账号不匹配。原登录已保留。");
            if (previous == null && AccountProfile.Load().Any(other => other.Id != profile.Id &&
                MatchesLogin(other, incoming.Identity)))
                throw new InvalidOperationException("该账号已在列表中，请选择原账号重新登录。");

            if (!active)
            {
                incoming.SaveSlot(home);
                return;
            }
            RequireIdle(MainHome);
            QuitDesktop(null, "原会话 Codex", progress, confirmEndProcess);
            Cache current = Cache.Load(MainHome);
            if (current == null || current.Identity != incoming.Identity)
                throw new InvalidOperationException("当前登录已改变，请核对后重试。");
            bool hadSavedCopy = HasCache(home);
            current.SaveRecoveryCopy(RecoveryFile);
            try
            {
                incoming.Save(MainHome);
                if (hadSavedCopy)
                    incoming.SaveSlot(home);
                DesktopLaunch.OpenOriginal();
            }
            catch
            {
                current.Save(MainHome);
                if (hadSavedCopy)
                    current.SaveSlot(home);
                throw;
            }
        });
    }

    private static bool MatchesLogin(AccountProfile profile, string identity)
    {
        var existing = Cache.Load(LoginHome(profile));
        return existing != null && existing.Identity == identity;
    }

    private sealed partial class Cache
    {
        internal static Cache ReadProtected(string root)
        {
            byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(ProtectedPath(root)), null,
                DataProtectionScope.CurrentUser);
            try
            {
                var value = Parse(Encoding.UTF8.GetString(clear));
                if (value == null)
                    throw new CryptographicException("无法验证加密的登录缓存。");
                return value;
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        internal static void Seal(string root)
        {
            string path = CachePath(root);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            using (var reader = new StreamReader(file, Encoding.UTF8))
            {
                var current = Parse(reader.ReadToEnd());
                if (current == null || IsMain(root))
                    throw new InvalidOperationException("无法验证该备用登录，已保留原文件。");
                current.SaveVerified(root);
                File.Delete(path);
            }
        }

        private void SaveVerified(string root)
        {
            byte[] clear = Encoding.UTF8.GetBytes(text);
            try
            {
                byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
                byte[] verified = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                try
                {
                    if (!clear.SequenceEqual(verified))
                        throw new CryptographicException("登录加密验证失败。");
                }
                finally { Array.Clear(verified, 0, verified.Length); }
                WriteAtomically(ProtectedPath(root), encrypted);
                if (ReadProtected(root).text != text)
                    throw new CryptographicException("登录缓存写入验证失败。");
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        internal void SaveSlot(string root)
        {
            if (IsMain(root))
                throw new InvalidOperationException("备用登录目录与 Codex 主目录重复。");
            Directory.CreateDirectory(root);
            if (File.Exists(CachePath(root)))
            {
                Save(root);
                if (File.Exists(ProtectedPath(root)))
                    Seal(root);
            }
            else
                SaveVerified(root);
        }
    }
}

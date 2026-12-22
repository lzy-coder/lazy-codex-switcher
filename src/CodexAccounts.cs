using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyProduct("Lazy Codex Switcher")]

internal static class Program
{
    internal const string DisplayName = "懒人版 Codex 切换器";
    internal static readonly System.Drawing.Icon AppIcon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(Program).Assembly.Location);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 4 && args[0] == "--desktop-child")
            {
                string profile = args[2] == "-" ? null : DecodePath(args[2]);
                DesktopLaunch.StartInPackage(args[1], profile, args[3] == "-" ? null : DecodePath(args[3]));
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var application = new System.Windows.Application();
            // The WPF message loop must preprocess keyboard input for modeless task windows.
            System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
            // Opening the desktop shortcut again should restore the existing tray window.
            bool first;
            using (var showWindow = new EventWaitHandle(false, EventResetMode.AutoReset,
                @"Local\LazyCodexSwitcher.ShowWindow", out first))
            {
                if (!first)
                {
                    showWindow.Set();
                    return 0;
                }

                var window = new AccountWindow();
                var listener = ThreadPool.RegisterWaitForSingleObject(showWindow, (state, timedOut) =>
                    window.Dispatcher.BeginInvoke(new Action(window.RestoreWindow)), null, Timeout.Infinite, false);
                try { return application.Run(window); }
                finally { listener.Unregister(null); }
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static string DecodePath(string value)
    {
        return Encoding.UTF8.GetString(Convert.FromBase64String(value));
    }
}

internal static class SharedWorkspace
{
    internal static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexAccountSwitcher");
    private static readonly string SettingsFile = Path.Combine(SettingsDirectory, "workspace.txt");

    internal static string Load()
    {
        if (File.Exists(SettingsFile))
            return File.ReadAllText(SettingsFile).TrimEnd('\r', '\n');

        string launcherDirectory = Path.GetDirectoryName(typeof(SharedWorkspace).Assembly.Location);
        DirectoryInfo parent = Directory.GetParent(launcherDirectory);
        return parent != null && File.Exists(Path.Combine(parent.FullName, "AGENTS.md")) ? parent.FullName : "";
    }

    internal static void Save(string directory)
    {
        SaveSetting(SettingsFile, Path.GetFullPath(directory));
    }

    internal static void SaveSetting(string path, string value)
    {
        Directory.CreateDirectory(SettingsDirectory);
        string temporary = Path.Combine(SettingsDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, value, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

internal sealed class AccountProfile
{
    internal const string DefaultName = "默认 Codex";

    private static readonly string Root = Path.Combine(SharedWorkspace.SettingsDirectory, "profiles");
    private static readonly string LayoutFile = Path.Combine(SharedWorkspace.SettingsDirectory, "account-layout.json");
    private static readonly string OriginalRemoved = Path.Combine(SharedWorkspace.SettingsDirectory, "original-account-removed");

    internal string Name { get; private set; }
    internal readonly string DirectoryPath;
    internal string Id { get { return DirectoryPath == null ? "default" : Path.GetFileName(DirectoryPath); } }

    public sealed class LayoutEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    internal AccountProfile(string name, string directoryPath)
    {
        Name = name;
        DirectoryPath = directoryPath;
    }

    internal static IEnumerable<AccountProfile> Load()
    {
        var profiles = ReadProfiles().ToList();
        foreach (LayoutEntry entry in ReadLayout())
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                continue;
            AccountProfile profile = profiles.FirstOrDefault(candidate => candidate.Id == entry.Id);
            if (profile == null)
                continue;
            profile.Name = entry.Name;
            profiles.Remove(profile);
            yield return profile;
        }
        foreach (AccountProfile profile in profiles)
            yield return profile;
    }

    private static LayoutEntry[] ReadLayout()
    {
        if (!File.Exists(LayoutFile))
            return new LayoutEntry[0];
        string json = File.ReadAllText(LayoutFile);
        try
        {
            return new JavaScriptSerializer().Deserialize<LayoutEntry[]>(json) ?? new LayoutEntry[0];
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        // A torn layout should not prevent recovery from the individual account directories.
        return new LayoutEntry[0];
    }

    private static IEnumerable<AccountProfile> ReadProfiles()
    {
        if (!File.Exists(OriginalRemoved))
            yield return new AccountProfile(DefaultName, null);
        if (!Directory.Exists(Root))
            yield break;

        var profiles = new List<AccountProfile>();
        foreach (string directory in Directory.EnumerateDirectories(Root))
        {
            Guid id;
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out id))
                continue;

            string label = Path.Combine(directory, "name.txt");
            if (File.Exists(label))
                profiles.Add(new AccountProfile(File.ReadAllText(label).Trim(), directory));
        }
        foreach (AccountProfile profile in profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase))
            yield return profile;
    }

    internal static AccountProfile Add(string name)
    {
        return NativeAccountSwitch.WithAccountLock(() =>
        {
            var profiles = Load().ToList();
            string label = ValidateName(name, null, profiles);
            var profile = new AccountProfile(label, Path.Combine(Root, Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(profile.DirectoryPath);
            profiles.Add(profile);
            SaveLayout(profiles);
            SharedWorkspace.SaveSetting(Path.Combine(profile.DirectoryPath, "name.txt"), label);
            return profile;
        });
    }

    internal void RemoveFromList(Action clearLogin)
    {
        var profiles = Load().ToArray();
        SaveLayout(profiles.Where(item => item.Id != Id));
        string label = DirectoryPath == null ? null : Path.Combine(DirectoryPath, "name.txt");
        try
        {
            if (label == null)
                SharedWorkspace.SaveSetting(OriginalRemoved, "1");
            else
                File.Delete(label);
            clearLogin();
        }
        catch
        {
            if (label == null)
                File.Delete(OriginalRemoved);
            else if (!File.Exists(label))
                SharedWorkspace.SaveSetting(label, Name);
            SaveLayout(profiles);
            throw;
        }
    }

    internal void Rename(string name)
    {
        NativeAccountSwitch.WithAccountLock(() =>
        {
            var profiles = Load().ToList();
            var current = profiles.FirstOrDefault(profile => profile.Id == Id);
            if (current == null)
                throw new InvalidOperationException("该账号已被移除。");
            current.Name = ValidateName(name, Id, profiles);
            SaveLayout(profiles);
            Name = current.Name;
        });
    }

    internal void Move(int offset, AccountProfile neighbor)
    {
        NativeAccountSwitch.WithAccountLock(() =>
        {
            var profiles = Load().ToList();
            int index = profiles.FindIndex(profile => profile.Id == Id);
            int target = index + offset;
            if (index < 0 || target < 0 || target >= profiles.Count || profiles[target].Id != neighbor.Id)
                throw new InvalidOperationException("账号顺序已变化，请重新打开切换器后再排序。");
            var item = profiles[index];
            profiles.RemoveAt(index);
            profiles.Insert(target, item);
            SaveLayout(profiles);
        });
    }

    private static void SaveLayout(IEnumerable<AccountProfile> profiles)
    {
        var entries = profiles.Select(profile => new LayoutEntry { Id = profile.Id, Name = profile.Name });
        SharedWorkspace.SaveSetting(LayoutFile, new JavaScriptSerializer().Serialize(entries.ToArray()));
    }

    private static string ValidateName(string name, string exceptId, IEnumerable<AccountProfile> profiles)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Length > 40 || name.Any(char.IsControl))
            throw new ArgumentException("请输入 1–40 个字符的账号备注。");
        if (profiles.Any(profile => profile.Id != exceptId && StringComparer.OrdinalIgnoreCase.Equals(profile.Name, name)))
            throw new ArgumentException("这个账号备注已经在列表中。");
        return name;
    }

    public override string ToString()
    {
        return Name;
    }
}

internal static class DesktopLaunch
{
    private const string ResolvePackage = @"
$ErrorActionPreference = 'Stop'
$package = Get-AppxPackage -Name 'OpenAI.Codex' |
    Sort-Object Version -Descending | Select-Object -First 1
if (-not $package) { throw 'OpenAI.Codex was not found for this Windows user.' }
$manifest = Get-AppxPackageManifest -Package $package.PackageFullName
$app = $manifest.Package.Applications.Application |
    Where-Object { $_.Id -eq 'App' } | Select-Object -First 1
if (-not $app) { throw 'The Codex desktop entry was not found in the Store package.' }
";

    internal static void OpenOriginal()
    {
        Launch(@"
Start-Process -FilePath (Join-Path $env:SystemRoot 'explorer.exe') `
    -ArgumentList ('shell:AppsFolder\' + $package.PackageFamilyName + '!' + $app.Id)
");
    }

    internal static void Open(string profileDirectory, string workspace)
    {
        string profileArg = profileDirectory == null ? "-" : EncodePath(profileDirectory);
        string workspaceArg = workspace == null ? "-" : EncodePath(workspace);
        string launch = @"
$desktopExe = Join-Path $package.InstallLocation $app.Executable
if (-not (Test-Path -LiteralPath $desktopExe -PathType Leaf)) {
    throw 'The Codex desktop executable was not found.'
}
$helper = " + PowerShellLiteral(typeof(DesktopLaunch).Assembly.Location) + @"
$childArgs = '--desktop-child ""' + $desktopExe + '"" " + profileArg + " " + workspaceArg + @"'
Invoke-CommandInDesktopPackage -PackageFamilyName $package.PackageFamilyName `
    -AppId $app.Id -Command $helper -Args $childArgs -PreventBreakaway | Out-Null
";
        Launch(launch);
    }

    private static void Launch(string launch)
    {
        string windowsPowerShell = Path.Combine(
            Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = windowsPowerShell,
            Arguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(ResolvePackage + launch)),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        using (Process launcher = Process.Start(startInfo))
        {
            string error = launcher.StandardError.ReadToEnd();
            launcher.WaitForExit();
            if (launcher.ExitCode != 0)
                throw new InvalidOperationException(error.Trim());
        }
    }

    internal static void StartInPackage(string desktopExe, string profileDirectory, string workspace)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = desktopExe,
            Arguments = workspace == null ? "" : "codex://new?path=" + Uri.EscapeDataString(workspace),
            WorkingDirectory = workspace ?? Path.GetDirectoryName(desktopExe),
            UseShellExecute = false
        };
        if (profileDirectory != null)
        {
            string codexHome = Path.Combine(profileDirectory, "codex-home");
            string electronHome = Path.Combine(profileDirectory, "electron");
            Directory.CreateDirectory(codexHome);
            Directory.CreateDirectory(electronHome);
            startInfo.Arguments = "--user-data-dir=\"" + electronHome + "\" " + startInfo.Arguments;
            startInfo.EnvironmentVariables["CODEX_HOME"] = codexHome;
            startInfo.EnvironmentVariables["CODEX_ELECTRON_USER_DATA_PATH"] = electronHome;
            startInfo.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
        }
        using (Process child = Process.Start(startInfo)) { }
    }

    private static string EncodePath(string value)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    }

    private static string PowerShellLiteral(string value)
    {
        return "'" + value.Replace("'", "''") + "'";
    }
}

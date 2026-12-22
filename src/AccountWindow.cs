using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;

internal sealed partial class AccountWindow : Window
{
    private readonly FrameworkElement surface;
    private readonly ListBox accounts;
    private readonly Button switchButton;
    private readonly Button refreshButton;
    private readonly Button addButton;
    private readonly Button taskButton;
    private readonly Button renameButton;
    private readonly Button moveUpButton;
    private readonly Button moveDownButton;
    private readonly Button removeButton;
    private readonly Button reloginButton;
    private readonly Button protectButton;
    private readonly TextBlock workspaceText;
    private readonly TextBlock statusText;
    private readonly ObservableCollection<AccountRow> rows = new ObservableCollection<AccountRow>();
    private readonly List<TaskWindow> taskWindows = new List<TaskWindow>();
    private readonly WinForms.NotifyIcon trayIcon;
    private WindowState restoreState = WindowState.Normal;
    private bool closed;
    private string workspace;
    private bool launching;
    private bool refreshing;
    private CancellationTokenSource loginAttempt;
    private bool exitAfterRefresh;
    private int loadingCatalogs;

    internal AccountWindow() : this(AccountProfile.Load().ToArray(), SharedWorkspace.Load(), NativeAccountSwitch.ActiveProfileId())
    {
        monitor = QuotaSettings.Load();
        foreach (var row in rows)
            row.SetThreshold(monitor.Threshold);
        Loaded += async (sender, args) =>
        {
            ScheduleRefresh();
            if (monitor.Minutes > 0)
                await RefreshUsage(automatic: true);
        };
    }

    internal AccountWindow(AccountProfile[] profiles, string project, string activeProfileId)
    {
        Title = Program.DisplayName;
        Width = 1080;
        Height = 685;
        MinWidth = 900;
        MinHeight = 530;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        SourceInitialized += (sender, args) =>
        {
            int enabled = 1;
            if (DwmSetWindowAttribute(OwnerHandle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(OwnerHandle, 19, ref enabled, sizeof(int));
        };
        using (Stream xaml = typeof(AccountWindow).Assembly.GetManifestResourceStream("LazyCodexSwitcher.Dashboard.xaml"))
            surface = (FrameworkElement)XamlReader.Load(xaml);
        Content = surface;
        Find<TextBlock>("ProductTitle").Text = Title;
        using (Stream logo = typeof(AccountWindow).Assembly.GetManifestResourceStream("LazyCodexSwitcher.Logo.png"))
        {
            Icon = BitmapFrame.Create(logo, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Find<Image>("ProductLogo").Source = Icon;
        }

        accounts = Find<ListBox>("Accounts");
        switchButton = Find<Button>("SwitchButton");
        refreshButton = Find<Button>("RefreshButton");
        addButton = Find<Button>("AddButton");
        taskButton = Find<Button>("TaskButton");
        renameButton = Find<Button>("RenameButton");
        moveUpButton = Find<Button>("MoveUpButton");
        moveDownButton = Find<Button>("MoveDownButton");
        removeButton = Find<Button>("RemoveButton");
        reloginButton = Find<Button>("ReloginButton");
        protectButton = Find<Button>("ProtectButton");
        workspaceText = Find<TextBlock>("WorkspaceText");
        statusText = Find<TextBlock>("StatusText");

        accounts.ItemsSource = rows;
        foreach (AccountProfile profile in profiles)
        {
            var row = new AccountRow(profile);
            row.SetActive(activeProfileId);
            rows.Add(row);
        }
        accounts.SelectedItem = rows.FirstOrDefault(row => row.IsActive) ?? rows.FirstOrDefault();
        SetWorkspace(project);
        UpdateAccountCount();
        DisplayDetails();
        statusText.Text = "双击账号即可切换。Codex 会短暂重开。";

        accounts.SelectionChanged += (sender, args) => DisplayDetails();
        accounts.MouseDoubleClick += async (sender, args) =>
        {
            if (ItemsControl.ContainerFromElement(accounts, args.OriginalSource as DependencyObject) != null)
                await OpenSelected();
        };
        accounts.KeyDown += async (sender, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                await OpenSelected();
            }
        };
        switchButton.Click += async (sender, args) => await OpenSelected();
        refreshButton.Click += async (sender, args) => await RefreshUsage();
        addButton.Click += async (sender, args) => await AddAndOpen();
        taskButton.Click += async (sender, args) => await ComposeTask();
        renameButton.Click += (sender, args) => RenameSelected();
        moveUpButton.Click += (sender, args) => MoveSelected(-1);
        moveDownButton.Click += (sender, args) => MoveSelected(1);
        removeButton.Click += (sender, args) => RemoveSelected();
        reloginButton.Click += async (sender, args) => await ReloginSelected();
        protectButton.Click += async (sender, args) => await ProtectLogins();
        Find<Button>("SettingsButton").Click += (sender, args) => EditQuotaSettings();
        refreshTimer.Tick += async (sender, args) => await RefreshUsage(automatic: true);
        Find<Button>("WorkspaceButton").Click += (sender, args) => PickWorkspace();
        Find<Button>("BillingButton").Click += (sender, args) => OpenBillingHelp();
        var trayMenu = new WinForms.ContextMenuStrip();
        trayMenu.Opening += (sender, args) =>
        {
            PopulateTray(trayMenu);
            args.Cancel = false;
        };
        trayIcon = new WinForms.NotifyIcon
        {
            Icon = Program.AppIcon,
            Text = Program.DisplayName,
            ContextMenuStrip = trayMenu
        };
        trayIcon.MouseClick += (sender, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
                RestoreWindow();
        };
        trayIcon.BalloonTipClicked += (sender, args) => RestoreWindow();
        StateChanged += (sender, args) =>
        {
            if (WindowState != WindowState.Minimized)
            {
                restoreState = WindowState;
                return;
            }
            trayIcon.Visible = true;
            Hide();
        };
        Closed += (sender, args) =>
        {
            closed = true;
            refreshTimer.Stop();
            trayIcon.Dispose();
            trayMenu.Dispose();
        };
        Closing += (sender, args) =>
        {
            if (launching)
            {
                args.Cancel = true;
                statusText.Text = "账号操作尚未结束，请稍候。";
            }
            else if (taskWindows.Count > 0)
            {
                args.Cancel = true;
                statusText.Text = "请先关闭任务窗口，再退出切换器。";
            }
            else if (refreshing || loadingCatalogs > 0)
            {
                args.Cancel = true;
                exitAfterRefresh = true;
                refreshTimer.Stop();
                UpdateButtons();
                statusText.Text = "正在结束账号查询，完成后自动退出。";
            }
            if (args.Cancel && trayIcon.Visible)
                Dispatcher.BeginInvoke(new Action(RestoreWindow));
        };
    }

    internal void RestoreWindow()
    {
        if (closed || Dispatcher.HasShutdownStarted)
            return;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = restoreState;
        trayIcon.Visible = false;
        Activate();
    }

    private T Find<T>(string name) where T : FrameworkElement
    {
        return (T)surface.FindName(name);
    }

    private IntPtr OwnerHandle { get { return new WindowInteropHelper(this).Handle; } }
    private AccountRow SelectedRow { get { return accounts.SelectedItem as AccountRow; } }

    private void SetWorkspace(string directory)
    {
        workspace = directory;
        workspaceText.Text = string.IsNullOrEmpty(directory) ? "选择项目文件夹" : directory;
        workspaceText.ToolTip = workspaceText.Text;
    }

    private void UpdateAccountCount()
    {
        Find<TextBlock>("AccountCount").Text = rows.Count + " 个账号";
    }

    internal void DisplayDetails()
    {
        AccountRow row = SelectedRow;
        AccountUsage value = row == null ? null : row.Usage;
        var name = Find<TextBlock>("SelectedName");
        var identity = Find<TextBlock>("SelectedIdentity");
        name.Text = row == null ? "未选择" : row.Name;
        name.ToolTip = name.Text;
        identity.Text = value == null ? "刷新配额后可核对登录身份" : value.Identity ?? value.Status;
        identity.ToolTip = identity.Text;
        Find<TextBlock>("SelectedQuota").Text = value == null ? "待刷新" : value.Details ?? value.Summary ?? "—";
        Find<TextBlock>("SelectedSubscription").Text = value == null ? "待刷新" : SubscriptionDetails(row);
        UpdateButtons();
    }

    private static string SubscriptionDetails(AccountRow row)
    {
        SubscriptionDate subscription = row.Usage.Subscription;
        if (subscription == null)
            return row.Subscription;
        string checkedAt = subscription.CheckedAt.HasValue
            ? " · 核查于 " + subscription.CheckedAt.Value.ToLocalTime().ToString("MM-dd") : "";
        return row.Subscription + "\n登录缓存" + checkedAt;
    }

    private void UpdateButtons()
    {
        AccountRow row = SelectedRow;
        bool hasSelection = row != null;
        switchButton.IsEnabled = hasSelection && !launching && !refreshing;
        addButton.IsEnabled = !launching && !refreshing;
        refreshButton.IsEnabled = !launching && !refreshing;
        taskButton.IsEnabled = hasSelection && !launching && !exitAfterRefresh;
        renameButton.IsEnabled = hasSelection && !launching;
        int index = accounts.SelectedIndex;
        bool canEditList = hasSelection && !launching && !refreshing;
        moveUpButton.IsEnabled = canEditList && index > 0;
        moveDownButton.IsEnabled = canEditList && index < rows.Count - 1;
        string removalBlock = hasSelection ? RemovalBlock(row) : null;
        removeButton.IsEnabled = canEditList && removalBlock == null;
        removeButton.ToolTip = removalBlock;
        reloginButton.IsEnabled = loginAttempt != null || (canEditList && removalBlock == null);
        reloginButton.Content = loginAttempt == null ? "重新登录" : "取消登录";
        protectButton.IsEnabled = !launching && !refreshing && rows.Count > 0;
    }

    private string RemovalBlock(AccountRow row)
    {
        if (taskWindows.Any(window => window.ProfileId == row.Profile.Id))
            return "请先关闭该账号的任务窗口。";
        return null;
    }

    internal async Task RefreshUsage(Func<AccountProfile, Task<AccountUsage>> read = null, bool automatic = false)
    {
        if (closed || refreshing || launching || exitAfterRefresh || rows.Count == 0 ||
            (automatic && OwnerHandle != IntPtr.Zero && !IsWindowEnabled(OwnerHandle)))
            return;

        refreshing = true;
        UpdateButtons();
        refreshButton.Content = "正在刷新…";
        statusText.Text = "正在读取各账号的配额…";
        bool readFromCli = read == null;
        read = read ?? (profile => Task.Run(() => CodexClient.ReadUsage(profile)));
        try
        {
            using (var slots = new SemaphoreSlim(4))
            {
                await Task.WhenAll(rows.Select(async row =>
                {
                    await slots.WaitAsync();
                    try
                    {
                        row.SetUsage(await read(row.Profile));
                        if (row == SelectedRow)
                            DisplayDetails();
                    }
                    finally { slots.Release(); }
                }));
            }
            if (closed)
                return;
            if (readFromCli)
                UpdateActiveProfile();
            foreach (var group in rows.Where(row => !string.IsNullOrEmpty(row.Usage.Identity)).GroupBy(row => row.Usage.Identity))
                if (group.Count() > 1)
                    foreach (AccountRow row in group)
                        row.MarkDuplicate();
            lastRefresh = DateTime.Now;
            ReportQuota();
        }
        catch (Exception error)
        {
            statusText.Text = "配额刷新失败，可以重试。";
            if (!automatic && !closed)
                ShowError(error);
        }
        finally
        {
            refreshButton.Content = "刷新全部配额";
            refreshing = false;
            UpdateButtons();
            if (exitAfterRefresh && loadingCatalogs == 0)
                Close();
        }
    }

    private async Task ProtectLogins()
    {
        if (launching || refreshing)
            return;
        if (MessageBox.Show(this, "使用当前 Windows 用户加密切换器中的备用登录？\n\n先退出独立登录窗口。查询和任务期间，Codex 需要临时使用登录文件，结束后切换器会重新加密。旧版切换器无法读取加密文件。",
            "加密备用登录", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        launching = true;
        UpdateButtons();
        try
        {
            int count = await Task.Run(() => NativeAccountSwitch.ProtectSavedLogins());
            statusText.Text = count == 0 ? "没有待加密的备用登录。" : "已加密 " + count + " 份备用登录。";
        }
        catch (Exception error) { ShowError(error); }
        finally
        {
            launching = false;
            UpdateButtons();
        }
    }

    private async Task ReloginSelected()
    {
        if (loginAttempt != null)
        {
            loginAttempt.Cancel();
            statusText.Text = "正在取消登录…";
            return;
        }
        var row = SelectedRow;
        if (row == null || launching || refreshing || RemovalBlock(row) != null)
            return;
        if (MessageBox.Show(this, "使用浏览器重新登录「" + row.Name + "」？请使用原账号和工作区。\n\n更新当前账号登录时，Codex 将短暂重开，请先保存工作。",
            "重新登录", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return;
        string staging = Path.Combine(SharedWorkspace.SettingsDirectory, "login-staging", Guid.NewGuid().ToString("N"));
        bool complete = false;
        launching = true;
        accounts.IsEnabled = false;
        statusText.Text = "请在浏览器中登录「" + row.Name + "」…";
        try
        {
            Directory.CreateDirectory(staging);
            using (var attempt = new CancellationTokenSource())
            {
                loginAttempt = attempt;
                UpdateButtons();
                await Task.Run(() => CodexClient.BrowserLogin(row.Profile, staging, attempt.Token));
                attempt.Token.ThrowIfCancellationRequested();
                loginAttempt = null;
                UpdateButtons();
            }
            var progress = new Progress<string>(message => statusText.Text = message);
            await Task.Run(() => NativeAccountSwitch.CompleteRelogin(row.Profile, staging, progress, ConfirmEnding));
            complete = true;
            statusText.Text = "已更新「" + row.Name + "」的登录。";
        }
        catch (OperationCanceledException) { statusText.Text = "已取消重新登录。"; }
        catch (Exception error)
        {
            statusText.Text = "未能完成重新登录。";
            ShowError(error);
        }
        finally
        {
            loginAttempt = null;
            accounts.IsEnabled = true;
            launching = false;
            UpdateButtons();
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, true);
            }
            catch (Exception) { ShowError(new IOException("临时登录目录未能清理，请检查 " + staging)); }
        }
        if (complete)
            await RefreshUsage();
    }

    private async Task AddAndOpen()
    {
        string name = EditName("添加账号", "", "添加并打开");
        if (name == null)
            return;

        try
        {
            var row = new AccountRow(AccountProfile.Add(name));
            row.SetThreshold(monitor.Threshold);
            rows.Add(row);
            accounts.SelectedItem = row;
            accounts.ScrollIntoView(row);
            UpdateAccountCount();
            await OpenSelected();
        }
        catch (Exception error) { ShowError(error); }
    }

    private void RenameSelected()
    {
        AccountRow row = SelectedRow;
        if (row == null)
            return;
        string name = EditName("修改账号备注", row.Name, "保存");
        if (name == null)
            return;
        try
        {
            row.Profile.Rename(name);
            row.Changed();
            DisplayDetails();
            statusText.Text = "已更新账号备注。";
        }
        catch (Exception error) { ShowError(error); }
    }

    private void MoveSelected(int offset)
    {
        int index = accounts.SelectedIndex;
        int target = index + offset;
        if (launching || refreshing || index < 0 || target < 0 || target >= rows.Count)
            return;

        AccountRow row = rows[index];
        try
        {
            row.Profile.Move(offset, rows[target].Profile);
            rows.Move(index, target);
            accounts.SelectedItem = row;
            accounts.ScrollIntoView(row);
            UpdateButtons();
            statusText.Text = "已保存账号顺序。";
        }
        catch (Exception error) { ShowError(error); }
    }

    private void RemoveSelected()
    {
        AccountRow row = SelectedRow;
        if (row == null || launching || refreshing || RemovalBlock(row) != null)
            return;

        string prompt = "从切换器移除「" + row.Name + "」？\n\n这会清除切换器保存的登录。Codex 当前登录、本地会话和项目文件会保留。重新添加时需要登录。";
        if (MessageBox.Show(this, prompt, "移除账号", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            NativeAccountSwitch.Forget(row.Profile);
            alerted.Remove(row.Profile.Id);
            int index = rows.IndexOf(row);
            rows.RemoveAt(index);
            string activeId = NativeAccountSwitch.ActiveProfileId();
            foreach (AccountRow item in rows)
                item.SetActive(activeId);
            accounts.SelectedIndex = Math.Min(index, rows.Count - 1);
            UpdateAccountCount();
            DisplayDetails();
            statusText.Text = rows.Count == 0 ? "账号列表已清空。可随时添加账号。" : "已移除「" + row.Name + "」。";
        }
        catch (Exception error) { ShowError(error); }
    }

    private string EditName(string title, string initial, string action)
    {
        var dialog = new Window
        {
            Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, Width = 390, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            FontFamily = FontFamily, FontSize = FontSize, Background = (Brush)surface.FindResource("Surface"),
            Foreground = (Brush)surface.FindResource("Text")
        };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "账号备注", FontWeight = FontWeights.SemiBold });
        var input = new TextBox
        {
            Text = initial, MaxLength = 40, Padding = new Thickness(11, 8, 11, 8),
            Margin = new Thickness(0, 9, 0, 16), Background = (Brush)surface.FindResource("Divider"),
            Foreground = dialog.Foreground, CaretBrush = dialog.Foreground
        };
        System.Windows.Automation.AutomationProperties.SetName(input, "账号备注");
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true, Style = (Style)surface.FindResource(typeof(Button)), Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = action, IsDefault = true, Style = (Style)surface.FindResource("Primary") };
        save.Click += (sender, args) => dialog.DialogResult = true;
        input.TextChanged += (sender, args) => save.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        save.IsEnabled = !string.IsNullOrWhiteSpace(initial);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.Loaded += (sender, args) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    private void OpenBillingHelp()
    {
        try
        {
            using (Process browser = Process.Start(
                "https://help.openai.com/en/articles/9039756-managing-billing-for-chatgpt-and-the-api-platform")) { }
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task ComposeTask()
    {
        AccountRow row = SelectedRow;
        if (row == null || (!Directory.Exists(workspace) && !PickWorkspace()))
            return;

        string identity = row.Usage == null ? null : row.Usage.Identity;
        var owner = new DialogOwner(OwnerHandle);
        using (var dialog = new TaskDialog(row.Profile, identity, workspace))
        {
            if (dialog.ShowDialog(owner) == WinForms.DialogResult.OK)
            {
                var output = new TaskWindow(row.Profile, dialog.Project, dialog.Prompt, identity, dialog.Options);
                output.FormClosed += (sender, args) =>
                {
                    taskWindows.Remove(output);
                    UpdateButtons();
                };
                taskWindows.Add(output);
                output.Show(owner);
                UpdateButtons();
            }
            if (dialog.CatalogLoading != null && !dialog.CatalogLoading.IsCompleted)
            {
                loadingCatalogs++;
                try { await dialog.CatalogLoading; }
                finally
                {
                    loadingCatalogs--;
                    if (exitAfterRefresh && !refreshing && loadingCatalogs == 0)
                        Close();
                }
            }
        }
    }

    private bool PickWorkspace()
    {
        try
        {
            using (var picker = new WinForms.FolderBrowserDialog
            {
                Description = "选择所有 Codex 账号共用的项目目录",
                SelectedPath = workspace,
                ShowNewFolderButton = false
            })
            {
                if (picker.ShowDialog(new DialogOwner(OwnerHandle)) != WinForms.DialogResult.OK)
                    return false;
                SharedWorkspace.Save(picker.SelectedPath);
                SetWorkspace(picker.SelectedPath);
                statusText.Text = "已保存共享项目目录。";
                return true;
            }
        }
        catch (Exception error)
        {
            ShowError(error);
            return false;
        }
    }

    private async Task OpenSelected()
    {
        AccountRow row = SelectedRow;
        if (row == null || launching || refreshing)
            return;

        string project = Directory.Exists(workspace) ? workspace : null;
        bool enrolling = row.Profile.DirectoryPath != null && !NativeAccountSwitch.HasSavedLogin(row.Profile);
        launching = true;
        UpdateButtons();
        statusText.Text = (enrolling ? "正在打开 " : "正在切换到 ") + row.Name + "…";
        var progress = new Progress<string>(message => statusText.Text = message);
        try
        {
            await Task.Run(() =>
            {
                if (enrolling)
                    NativeAccountSwitch.OpenEnrollment(row.Profile, project);
                else
                    NativeAccountSwitch.Open(row.Profile, progress, ConfirmEnding);
            });
            if (!enrolling)
            {
                UpdateActiveProfile();
            }
            statusText.Text = enrolling ? "请在新窗口完成一次登录。" : "已载入 " + row.Name + " 的登录，正在打开原 Codex。";
        }
        catch (Exception error)
        {
            statusText.Text = "打开失败，可选择该账号重试。";
            ShowError(error);
        }
        finally
        {
            launching = false;
            UpdateButtons();
        }
    }

    private bool ConfirmEnding(string description)
    {
        return (bool)Dispatcher.Invoke(new Func<bool>(() =>
        {
            if (trayIcon.Visible)
                RestoreWindow();
            return MessageBox.Show(this, description + "没有完全退出。结束这个进程可能中断正在运行的任务。是否结束它并继续换号？",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }));
    }

    private void ShowError(Exception error)
    {
        if (trayIcon.Visible)
            RestoreWindow();
        MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private sealed class DialogOwner : WinForms.IWin32Window
    {
        public IntPtr Handle { get; private set; }
        internal DialogOwner(IntPtr handle) { Handle = handle; }
    }
}

internal sealed class AccountRow : INotifyPropertyChanged
{
    private static readonly Regex Percentage = new Regex(@"(\d{1,3})%", RegexOptions.CultureInvariant);
    internal readonly AccountProfile Profile;
    internal AccountUsage Usage { get; private set; }
    public string Name { get { return Profile.Name; } }
    public bool IsActive { get; private set; }
    public string Plan { get; private set; }
    public string Quota { get; private set; }
    public string QuotaLabel { get { return Quota.Replace(" · ", "\n"); } }
    public int QuotaPercent { get; private set; }
    private int threshold = 10;
    public bool IsLow { get { return threshold > 0 && QuotaPercent >= 0 && QuotaPercent <= threshold; } }

    internal void SetThreshold(int value)
    {
        threshold = value;
        Changed();
    }
    public string Reset { get; private set; }
    public string ResetLabel { get { return Reset.Replace(" · ", "\n"); } }
    public string Subscription { get; private set; }
    public event PropertyChangedEventHandler PropertyChanged;

    internal AccountRow(AccountProfile profile)
    {
        Profile = profile;
        Plan = "待查询";
        Quota = Reset = Subscription = "—";
        QuotaPercent = -1;
    }

    internal void SetActive(string activeId)
    {
        IsActive = Profile.Id == activeId;
        Changed();
    }

    internal void SetUsage(AccountUsage value)
    {
        Usage = value;
        Plan = value.Status;
        Reset = value.ResetTime ?? "—";
        Quota = value.Summary ?? "—";
        QuotaPercent = Percentage.Matches(Quota).Cast<Match>().Select(match => int.Parse(match.Groups[1].Value)).DefaultIfEmpty(-1).Min();
        Subscription = value.Subscription == null ? (string.IsNullOrEmpty(value.Identity) ? "—" : "未提供")
            : value.Subscription.DisplayDate + (value.Subscription.EffectiveUntil <= DateTimeOffset.UtcNow ? "（待核对）" : "");
        Changed();
    }

    internal void MarkDuplicate()
    {
        Plan = "重复登录";
        Changed();
    }

    internal void Changed()
    {
        var notify = PropertyChanged;
        if (notify != null)
            notify(this, new PropertyChangedEventArgs(null));
    }
}

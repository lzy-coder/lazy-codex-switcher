using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

internal sealed class QuotaSettings
{
    private static readonly string SettingsFile = Path.Combine(SharedWorkspace.SettingsDirectory, "quota-settings.json");

    public int Minutes { get; set; }
    public int Threshold { get; set; }

    public QuotaSettings()
    {
        Minutes = 10;
        Threshold = 10;
    }

    internal static QuotaSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var value = new JavaScriptSerializer().Deserialize<QuotaSettings>(File.ReadAllText(SettingsFile));
                if (value != null && value.IsValid)
                    return value;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return new QuotaSettings();
    }

    internal bool IsValid
    {
        get { return Minutes >= 0 && Minutes <= 1440 && Threshold >= 0 && Threshold <= 100; }
    }

    internal void Save()
    {
        if (!IsValid)
            throw new ArgumentOutOfRangeException();
        SharedWorkspace.SaveSetting(SettingsFile, new JavaScriptSerializer().Serialize(this));
    }
}

internal sealed partial class AccountWindow
{
    private readonly DispatcherTimer refreshTimer = new DispatcherTimer();
    private readonly HashSet<string> alerted = new HashSet<string>();
    private QuotaSettings monitor = new QuotaSettings();
    private DateTime? lastRefresh;

    private void UpdateActiveProfile()
    {
        string active = NativeAccountSwitch.ActiveProfileId();
        foreach (AccountRow item in rows)
            item.SetActive(active);
    }

    private void ScheduleRefresh()
    {
        refreshTimer.Stop();
        if (monitor.Minutes == 0)
            return;
        refreshTimer.Interval = TimeSpan.FromMinutes(monitor.Minutes);
        refreshTimer.Start();
    }

    private void ReportQuota()
    {
        var warnings = new List<string>();
        foreach (var row in rows)
        {
            if (row.QuotaPercent < 0)
                continue;
            if (!row.IsLow)
                alerted.Remove(row.Profile.Id);
            else if (alerted.Add(row.Profile.Id))
                warnings.Add(row.Name + " 剩 " + row.QuotaPercent + "%");
        }

        string summary = "配额更新于 " + lastRefresh.Value.ToString("HH:mm");
        int unknown = rows.Count(row => row.QuotaPercent < 0);
        if (unknown > 0)
            summary += " · " + unknown + " 个账号暂无数据";
        int low = rows.Count(row => row.IsLow);
        if (low > 0)
            summary += " · " + low + " 个账号额度偏低";
        statusText.Text = summary;
        if (warnings.Count == 0)
            return;
        string message = string.Join("，", warnings.Take(3));
        if (warnings.Count > 3)
            message += " 等 " + warnings.Count + " 个账号";
        if (trayIcon.Visible)
            trayIcon.ShowBalloonTip(7000, "Codex 额度偏低", message, WinForms.ToolTipIcon.Warning);
        else
            statusText.Text = "额度提醒 · " + message;
    }

    private void PopulateTray(WinForms.ContextMenuStrip menu)
    {
        while (menu.Items.Count > 0)
            menu.Items[0].Dispose();

        bool ready = !launching && !refreshing && !exitAfterRefresh && IsEnabled;
        menu.Items.Add("打开切换器", null, (sender, args) => RestoreWindow());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        string updated = lastRefresh.HasValue ? " · " + lastRefresh.Value.ToString("HH:mm") : "";
        menu.Items.Add(refreshing ? "正在刷新配额…" : "切换账号" + updated).Enabled = false;
        foreach (var row in rows)
        {
            string quota = row.QuotaPercent < 0 ? (row.Usage == null ? "待刷新" : row.Usage.Summary ?? row.Plan) : row.Quota;
            var item = new WinForms.ToolStripMenuItem(row.Name.Replace("&", "&&") + "    " + quota)
            {
                Checked = row.IsActive,
                Enabled = ready && !row.IsActive,
                ToolTipText = row.Reset == "—" ? row.Plan : "重置时间  " + row.Reset
            };
            item.Click += async (sender, args) =>
            {
                if (launching || refreshing || !rows.Contains(row) || !IsEnabled)
                    return;
                accounts.SelectedItem = row;
                accounts.ScrollIntoView(row);
                await OpenSelected();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add("刷新全部配额", null, async (sender, args) => await RefreshUsage()).Enabled = ready && rows.Count > 0;
        menu.Items.Add("配额设置", null, (sender, args) =>
        {
            RestoreWindow();
            EditQuotaSettings();
        }).Enabled = ready;
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出切换器", null, (sender, args) => Close());
    }

    private TextBox SettingsField(StackPanel panel, string label, int currentValue)
    {
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
        var field = new TextBox
        {
            Text = currentValue.ToString(), MaxLength = 4, Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 7, 0, 15), Background = (Brush)surface.FindResource("Divider"),
            Foreground = (Brush)surface.FindResource("Text"), CaretBrush = (Brush)surface.FindResource("Text")
        };
        System.Windows.Automation.AutomationProperties.SetName(field, label);
        panel.Children.Add(field);
        return field;
    }

    private void EditQuotaSettings()
    {
        var dialog = new Window
        {
            Title = "配额设置", Owner = this, ShowInTaskbar = false, Width = 390,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Background = (Brush)surface.FindResource("Surface"),
            Foreground = (Brush)surface.FindResource("Text"), FontFamily = FontFamily, FontSize = FontSize
        };
        var panel = new StackPanel { Margin = new Thickness(22) };
        var minutes = SettingsField(panel, "自动刷新间隔（分钟，0–1440）", monitor.Minutes);
        var threshold = SettingsField(panel, "剩余额度提醒（%，0–100）", monitor.Threshold);
        panel.Children.Add(new TextBlock
        {
            Text = "填 0 可关闭对应功能。任一周期剩余额度达到或低于阈值时提醒一次，恢复后可再次提醒。",
            Foreground = (Brush)surface.FindResource("Muted"), TextWrapping = TextWrapping.Wrap, LineHeight = 21
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,18,0,0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Style = (Style)surface.FindResource(typeof(Button)), Margin = new Thickness(0,0,8,0) };
        var save = new Button { Content = "保存", IsDefault = true, Style = (Style)surface.FindResource("Primary") };
        save.Click += (sender, args) =>
        {
            int interval, percent;
            if (!int.TryParse(minutes.Text, out interval) || !int.TryParse(threshold.Text, out percent) ||
                interval < 0 || interval > 1440 || percent < 0 || percent > 100)
            {
                MessageBox.Show(dialog, "请输入 0–1440 的整数分钟和 0–100 的整数百分比。", dialog.Title);
                return;
            }
            var changed = new QuotaSettings { Minutes = interval, Threshold = percent };
            try { changed.Save(); }
            catch (Exception error) { MessageBox.Show(dialog, error.Message, dialog.Title); return; }
            if (monitor.Threshold != changed.Threshold)
                alerted.Clear();
            monitor = changed;
            foreach (var row in rows)
                row.SetThreshold(monitor.Threshold);
            ScheduleRefresh();
            dialog.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        if (dialog.ShowDialog() == true)
            statusText.Text = monitor.Minutes == 0 ? "自动刷新已关闭。" : "每 " + monitor.Minutes + " 分钟自动刷新配额。";
    }
}

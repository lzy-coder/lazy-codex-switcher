using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class TaskTheme
{
    internal static readonly Color Canvas = Color.FromArgb(16, 19, 23);
    internal static readonly Color Panel = Color.FromArgb(27, 33, 40);
    internal static readonly Color Text = Color.FromArgb(239, 242, 246);
    internal static readonly Color Muted = Color.FromArgb(164, 178, 193);
    internal static readonly Color Accent = Color.FromArgb(201, 241, 116);

    internal static void Apply(Control container)
    {
        container.BackColor = Canvas;
        container.ForeColor = Text;
        foreach (Control control in container.Controls)
        {
            if (control is Panel)
                Apply(control);
            var box = control as TextBoxBase;
            if (box != null)
            {
                box.BackColor = Panel;
                box.ForeColor = Text;
                box.BorderStyle = BorderStyle.FixedSingle;
            }
            var picker = control as ComboBox;
            if (picker != null)
            {
                picker.FlatStyle = FlatStyle.Flat;
                picker.BackColor = Panel;
                picker.ForeColor = Text;
                picker.DrawMode = DrawMode.OwnerDrawFixed;
                picker.ItemHeight = picker.Font.Height + 7;
                picker.DrawItem += DrawOption;
            }
            var button = control as Button;
            if (button != null)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderSize = 0;
                button.BackColor = Accent;
                button.ForeColor = Canvas;
                button.Padding = new Padding(12, 4, 12, 4);
                button.MinimumSize = new Size(92, 33);
            }
        }
    }

    private static void DrawOption(object sender, DrawItemEventArgs args)
    {
        var picker = (ComboBox)sender;
        bool selected = (args.State & DrawItemState.Selected) != 0 &&
            (args.State & DrawItemState.ComboBoxEdit) == 0;
        var background = selected ? Color.FromArgb(51, 65, 77) : Panel;
        using (var fill = new SolidBrush(background))
            args.Graphics.FillRectangle(fill, args.Bounds);
        if (args.Index < 0 || args.Index >= picker.Items.Count)
            return;
        var inset = Rectangle.Inflate(args.Bounds, -5, 0);
        TextRenderer.DrawText(args.Graphics, picker.GetItemText(picker.Items[args.Index]),
            picker.Font, inset, picker.Enabled ? Text : Muted, TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        args.DrawFocusRectangle();
    }
}

internal sealed class TaskDialog : Form
{
    private static readonly TaskOption Inherit = new TaskOption(null, "使用 Codex 设置");
    private readonly TextBox project = new TextBox();
    private readonly ComboBox models = CreatePicker("模型");
    private readonly ComboBox reasoningEfforts = CreatePicker("推理强度");
    private readonly ComboBox speedModes = CreatePicker("速度模式");
    private readonly Label modelStatus = new Label();
    private readonly TaskPromptBox prompt = new TaskPromptBox();
    private readonly ToolTip optionHelp = new ToolTip();
    private TaskModel defaultModel;
    internal Task CatalogLoading { get; private set; }

    internal string Project { get { return project.Text; } }
    internal string Prompt { get { return prompt.Text; } }
    internal TaskOptions Options
    {
        get { return new TaskOptions((TaskOption)models.SelectedItem, (TaskOption)reasoningEfforts.SelectedItem,
            (TaskOption)speedModes.SelectedItem); }
    }

    internal TaskDialog(AccountProfile profile, string identity, string workspace)
    {
        Text = "给 " + profile.Name + " 下任务";
        Icon = Program.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Microsoft YaHei UI", 10);
        ClientSize = new Size(660, 490);
        MinimumSize = new Size(560, 455);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 2, RowCount = 9 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < 7; row++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        var directoryLabel = new Label
        {
            Text = string.IsNullOrEmpty(identity) ? "共享项目目录" : identity + "   ·   共享项目目录",
            AutoSize = true
        };
        layout.Controls.Add(directoryLabel, 0, 0);
        layout.SetColumnSpan(directoryLabel, 2);
        project.ReadOnly = true;
        project.Dock = DockStyle.Fill;
        project.Text = workspace;
        layout.Controls.Add(project, 0, 1);
        layout.SetColumnSpan(project, 2);
        layout.Controls.Add(new Label { Text = "模型", AutoSize = true, Margin = new Padding(3, 8, 3, 0) }, 0, 2);
        models.Items.Add(new TaskOption(null, "使用默认模型"));
        models.SelectedIndex = 0;
        layout.Controls.Add(models, 0, 3);
        layout.SetColumnSpan(models, 2);
        modelStatus.Text = "正在读取所选账号的模型…";
        modelStatus.AutoSize = true;
        modelStatus.ForeColor = TaskTheme.Muted;
        layout.Controls.Add(modelStatus, 0, 4);
        layout.SetColumnSpan(modelStatus, 2);

        var settings = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 0) };
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        settings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        settings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        settings.Controls.Add(new Label { Text = "推理强度", AutoSize = true }, 0, 0);
        settings.Controls.Add(reasoningEfforts, 0, 1);
        settings.Controls.Add(new Label { Text = "速度模式", AutoSize = true }, 1, 0);
        settings.Controls.Add(speedModes, 1, 1);
        layout.Controls.Add(settings, 0, 5);
        layout.SetColumnSpan(settings, 2);
        reasoningEfforts.SelectedIndexChanged += (sender, args) => ShowOptionHelp(reasoningEfforts);
        speedModes.SelectedIndexChanged += (sender, args) => ShowOptionHelp(speedModes);
        models.SelectedIndexChanged += (sender, args) => UpdateModelOptions();
        UpdateModelOptions();

        layout.Controls.Add(new Label { Text = "任务内容", AutoSize = true, Margin = new Padding(3, 8, 3, 0) }, 0, 6);
        layout.Controls.Add(prompt, 0, 7);
        layout.SetColumnSpan(prompt, 2);

        var submit = new Button { Text = "下发任务", AutoSize = true, Enabled = false };
        prompt.SubmitRequested += (sender, args) => submit.PerformClick();
        project.TextChanged += (sender, args) => submit.Enabled = Ready();
        prompt.TextChanged += (sender, args) => submit.Enabled = Ready();
        submit.Click += (sender, args) =>
        {
            if (Ready())
                DialogResult = DialogResult.OK;
        };
        var shortcutHint = new Label { Text = "Enter 发送 · Shift+Enter 换行", AutoSize = true, Anchor = AnchorStyles.Left };
        shortcutHint.ForeColor = TaskTheme.Muted;
        layout.Controls.Add(shortcutHint, 0, 8);
        layout.Controls.Add(submit, 1, 8);
        TaskTheme.Apply(this);
        settings.MinimumSize = new Size(0, Font.Height + reasoningEfforts.Height + 14);
        Shown += async (sender, args) =>
        {
            prompt.Focus();
            CatalogLoading = LoadModels(profile, workspace, identity);
            await CatalogLoading;
        };
    }

    private static ComboBox CreatePicker(string name)
    {
        return new ComboBox { AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    }

    private void UpdateModelOptions()
    {
        var model = (models.SelectedItem as TaskModel) ?? defaultModel;
        SetChoices(reasoningEfforts, model == null ? Enumerable.Empty<TaskOption>() : model.ReasoningEfforts);
        SetChoices(speedModes, model == null ? Enumerable.Empty<TaskOption>() : model.SpeedModes);
    }

    private static void SetChoices(ComboBox picker, IEnumerable<TaskOption> choices)
    {
        var previous = picker.SelectedItem as TaskOption;
        var options = choices.ToArray();
        picker.BeginUpdate();
        picker.Items.Clear();
        picker.Items.Add(Inherit);
        picker.Items.AddRange(options);
        int match = previous == null ? -1 : Array.FindIndex(options, option => option.Id == previous.Id);
        picker.SelectedIndex = match + 1;
        picker.Enabled = options.Length > 0;
        picker.EndUpdate();
    }

    private void ShowOptionHelp(ComboBox picker)
    {
        var selected = picker.SelectedItem as TaskOption;
        optionHelp.SetToolTip(picker, selected == null ? null : selected.Description);
    }

    private async Task LoadModels(AccountProfile profile, string workspace, string identity)
    {
        TaskCatalog catalog;
        try
        {
            catalog = await Task.Run(() => CodexClient.ReadTaskCatalog(profile, workspace, identity));
        }
        catch
        {
            if (!IsDisposed && !Disposing && Visible)
                modelStatus.Text = "暂时无法读取模型列表，任务可使用 Codex 默认设置。";
            return;
        }
        if (IsDisposed || Disposing || !Visible)
            return;

        defaultModel = catalog.DefaultModel;
        foreach (TaskModel model in catalog.Models)
            models.Items.Add(model);
        UpdateModelOptions();
        modelStatus.Text = "Codex 未返回可选模型，任务可使用默认设置。";
        modelStatus.Visible = catalog.Models.Count == 0;
    }

    private bool Ready()
    {
        return Directory.Exists(project.Text) && !string.IsNullOrWhiteSpace(prompt.Text);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            optionHelp.Dispose();
        base.Dispose(disposing);
    }

}

internal sealed class TaskPromptBox : TextBox
{
    private const int ImeStartComposition = 0x010D;
    private const int ImeEndComposition = 0x010E;
    private bool composing;

    internal event EventHandler SubmitRequested;

    internal TaskPromptBox()
    {
        Dock = DockStyle.Fill;
        Multiline = true;
        AcceptsReturn = true;
        ScrollBars = ScrollBars.Vertical;
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData != Keys.Enter || composing)
            return base.ProcessCmdKey(ref message, keyData);

        var submit = SubmitRequested;
        if (submit != null)
            submit(this, EventArgs.Empty);
        return true;
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == ImeStartComposition)
            composing = true;
        else if (message.Msg == ImeEndComposition)
            composing = false;
        base.WndProc(ref message);
    }
}

internal sealed class TaskWindow : Form
{
    private const string ShortcutHint = "Enter 发送 · Shift+Enter 换行";
    private readonly TextBox output = new TextBox();
    private readonly RichTextBox chat = new RichTextBox
    {
        Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false,
        ScrollBars = RichTextBoxScrollBars.Vertical, AccessibleName = "对话记录"
    };
    private readonly TaskPromptBox input = new TaskPromptBox { AccessibleName = "继续对话" };
    private readonly Button send = new Button { Text = "发送", AutoSize = true, Enabled = false };
    private readonly Label status = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly AccountProfile profile;
    private readonly string directory;
    private readonly TaskOptions options;
    private string expectedIdentity;
    private string loginHome;
    private Guid? sessionId;
    private Process child;
    private bool running;
    private bool sessionUnavailable;
    private bool cancelled;

    internal string ProfileId { get { return profile.Id; } }

    internal TaskWindow(AccountProfile profile, string directory, string prompt, string expectedIdentity, TaskOptions options)
    {
        this.profile = profile;
        this.directory = directory;
        this.expectedIdentity = expectedIdentity;
        this.options = options;
        Text = "Codex 对话 · " + profile.Name;
        Icon = Program.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Microsoft YaHei UI", 10);
        ClientSize = new Size(800, 610);
        MinimumSize = new Size(560, 410);
        output.Multiline = true;
        output.ReadOnly = true;
        output.ScrollBars = ScrollBars.Vertical;
        output.Dock = DockStyle.Fill;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var info = new Label
        {
            Text = profile.Name + "    /    " + options.Model.DisplayName + "    ·    " +
                options.ReasoningEffort.DisplayName + "    ·    " + options.SpeedMode.DisplayName,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false
        };
        var toggle = new Button { Text = "运行日志", AutoSize = true, Margin = new Padding(3, 0, 3, 10) };
        layout.Controls.Add(info, 0, 0);
        layout.Controls.Add(toggle, 1, 0);
        var transcript = new Panel { Dock = DockStyle.Fill };
        transcript.Controls.Add(chat);
        transcript.Controls.Add(output);
        output.Visible = false;
        toggle.Click += (sender, args) =>
        {
            output.Visible = !output.Visible;
            chat.Visible = !output.Visible;
            toggle.Text = output.Visible ? "返回对话" : "运行日志";
        };
        layout.Controls.Add(transcript, 0, 1);
        layout.SetColumnSpan(transcript, 2);
        layout.Controls.Add(new Label { Text = "继续对话", AutoSize = true, Margin = new Padding(3, 12, 3, 4) }, 0, 2);
        layout.Controls.Add(input, 0, 3);
        layout.SetColumnSpan(input, 2);
        status.Text = ShortcutHint;
        status.ForeColor = TaskTheme.Muted;
        layout.Controls.Add(status, 0, 4);
        layout.Controls.Add(send, 1, 4);
        Controls.Add(layout);
        TaskTheme.Apply(this);
        toggle.BackColor = TaskTheme.Panel;
        toggle.ForeColor = TaskTheme.Text;
        chat.BorderStyle = BorderStyle.None;
        transcript.Padding = new Padding(14, 12, 10, 10);
        transcript.BackColor = TaskTheme.Panel;

        input.TextChanged += (sender, args) => UpdateSend();
        input.SubmitRequested += (sender, args) => send.PerformClick();
        send.Click += async (sender, args) =>
        {
            string message = input.Text;
            input.Clear();
            input.Focus();
            await RunTurn(message);
        };
        Shown += async (sender, args) =>
        {
            input.Focus();
            await RunTurn(prompt);
        };
    }

    private void UpdateSend()
    {
        send.Enabled = !running && !sessionUnavailable && !string.IsNullOrWhiteSpace(input.Text);
    }

    private void AppendMessage(string speaker, string message, Color color)
    {
        if (chat.TextLength > 250000)
        {
            chat.Select(0, 50000);
            chat.SelectedText = "";
        }
        chat.Select(chat.TextLength, 0);
        chat.SelectionColor = color;
        chat.AppendText(speaker + Environment.NewLine);
        chat.SelectionColor = TaskTheme.Text;
        chat.AppendText(message.TrimEnd() + Environment.NewLine + Environment.NewLine);
        chat.ScrollToCaret();
    }

    private async Task RunTurn(string message)
    {
        if (running || sessionUnavailable || string.IsNullOrWhiteSpace(message))
            return;

        running = true;
        UpdateSend();
        AppendMessage("你", message, TaskTheme.Muted);
        status.Text = "正在核对所选账号…";
        bool succeeded = false;
        IDisposable loginLease = null;
        try
        {
            loginHome = loginHome ?? NativeAccountSwitch.LoginHome(profile);
            loginLease = await Task.Run(() => NativeAccountSwitch.UseLogin(profile, loginHome));
            if (IsDisposed || cancelled)
                return;
            string identity = await Task.Run(() => CodexClient.VerifyChatGpt(profile, loginHome));
            if (IsDisposed || cancelled)
                return;
            if (!string.IsNullOrEmpty(expectedIdentity) && identity != expectedIdentity)
                throw new InvalidOperationException("该对话的登录身份已变化。请先切回「" + profile.Name + "」，再在此窗口重试。");
            expectedIdentity = identity ?? expectedIdentity;

            if (output.TextLength == 0)
                output.AppendText("执行账号  " + (identity ?? profile.Name) + Environment.NewLine +
                    "项目目录  " + directory + Environment.NewLine +
                    "模型  " + options.Model.DisplayName + Environment.NewLine +
                    "推理强度  " + options.ReasoningEffort.DisplayName + Environment.NewLine +
                    "速度模式  " + options.SpeedMode.DisplayName + Environment.NewLine +
                    "模型连接  HTTPS" + Environment.NewLine + Environment.NewLine);
            else
                output.AppendText(Environment.NewLine);

            status.Text = "Codex 正在回复…";
            var startInfo = CodexClient.ConfigureTask(profile, directory, options, loginHome, sessionId);
            bool readSessionId = !sessionId.HasValue;
            Guid? startedSession = null;
            bool seenBanner = false;
            int headerSeparators = 0;
            using (Process runner = Process.Start(startInfo))
            {
                child = runner;
                // Text mode puts the complete log on stderr and the final reply on stdout.
                runner.ErrorDataReceived += (sender, args) =>
                {
                    string line = args.Data;
                    if (readSessionId && line != null && !startedSession.HasValue)
                    {
                        if (line.StartsWith("OpenAI Codex ", StringComparison.Ordinal))
                            seenBanner = true;
                        if (seenBanner && line == "--------")
                            headerSeparators++;
                        const string prefix = "session id: ";
                        Guid id;
                        if (headerSeparators == 1 && line.StartsWith(prefix, StringComparison.Ordinal) &&
                            Guid.TryParseExact(line.Substring(prefix.Length).Trim(), "D", out id))
                            startedSession = id;
                    }
                    AppendFromWorker(line);
                };
                var answer = runner.StandardOutput.ReadToEndAsync();
                runner.BeginErrorReadLine();
                byte[] bytes = Encoding.UTF8.GetBytes(message);
                await runner.StandardInput.BaseStream.WriteAsync(bytes, 0, bytes.Length);
                runner.StandardInput.Close();
                await Task.Run(() => runner.WaitForExit());
                string reply = await answer;
                if (IsDisposed || cancelled)
                    return;
                sessionId = sessionId ?? startedSession;
                succeeded = runner.ExitCode == 0;
                sessionUnavailable = succeeded && !sessionId.HasValue;
                if (!string.IsNullOrWhiteSpace(reply))
                    AppendMessage("Codex", reply, TaskTheme.Accent);
                if (!succeeded || string.IsNullOrWhiteSpace(reply))
                    AppendMessage("任务提示", succeeded ? "本轮未返回文字，请查看运行日志。" :
                        "本轮未完成，退出码 " + runner.ExitCode + "。请查看运行日志。", Color.LightSalmon);
                output.AppendText(Environment.NewLine +
                    (succeeded ? "本轮完成。" : "本轮结束，退出码 " + runner.ExitCode + "。") + Environment.NewLine);
            }
        }
        catch (Exception error)
        {
            if (!IsDisposed && !cancelled)
            {
                AppendMessage("任务提示", error.Message, Color.LightSalmon);
                output.AppendText(Environment.NewLine + error.Message);
            }
        }
        finally
        {
            try
            {
                if (loginLease != null)
                    loginLease.Dispose();
            }
            catch (Exception error)
            {
                if (!IsDisposed && !cancelled)
                {
                    AppendMessage("登录缓存", error.Message, Color.LightSalmon);
                    output.AppendText(Environment.NewLine + error.Message + Environment.NewLine);
                }
            }
            child = null;
            running = false;
            if (cancelled && !IsDisposed)
                Close();
            if (!IsDisposed && !cancelled)
            {
                if (!succeeded && string.IsNullOrEmpty(input.Text))
                    input.Text = message;
                status.Text = sessionUnavailable ? "Codex 未返回会话 ID，无法继续此对话。" : ShortcutHint;
                UpdateSend();
            }
        }
    }

    private void AppendFromWorker(string line)
    {
        if (line == null)
            return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (output.TextLength > 200000)
                {
                    output.Select(0, 50000);
                    output.SelectedText = "";
                }
                output.AppendText(line + Environment.NewLine);
            }));
        }
        catch (InvalidOperationException) { }
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        if (running && cancelled)
        {
            args.Cancel = true;
            return;
        }
        if (child != null && !child.HasExited)
        {
            if (MessageBox.Show(this, "任务仍在运行。结束该任务并关闭窗口？", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                args.Cancel = true;
                return;
            }
            try { if (child != null && !child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception)
            {
                args.Cancel = true;
                status.Text = "无法结束任务，请稍后重试。";
                return;
            }
        }
        cancelled = true;
        if (running)
        {
            args.Cancel = true;
            input.Enabled = false;
            status.Text = "正在关闭任务并清理登录缓存…";
            return;
        }
        base.OnFormClosing(args);
    }
}

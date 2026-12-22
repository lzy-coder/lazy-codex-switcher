using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using System.Runtime.InteropServices;

internal static class TestTray
{
    static int result = 1;
    private class TestOwner : Forms.IWin32Window
    {
        public IntPtr Handle { get; set; }
    }
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wp,IntPtr lp);
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    static string root = Environment.GetEnvironmentVariable("SWITCHER_REVIEW_FIXTURE");
    static string slots = SharedWorkspace.SettingsDirectory;
    static string mainDir = NativeAccountSwitch.MainHome;
    static string mainAuth = Path.Combine(mainDir, "auth.json");
    static string recovery = Path.Combine(slots,"previous-login.dpapi");
    static string Saved(AccountProfile p)
    {
        return p.DirectoryPath == null ? Path.Combine(slots,"original-account") : Path.Combine(p.DirectoryPath, "codex-home");
    }
    static string Login(string alias, int revision = 0)
    {
        string payload = "{\"iss\":\"https://auth.openai.com\",\"sub\":\"" + alias + "\"}";
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+','-').Replace('/','_');
        return "{\"auth_mode\":\"chatgpt\",\"tokens\":{\"id_token\":\"a." + encoded + ".b\",\"account_id\":\"test\",\"access_token\":\"dummy"+revision+"\",\"refresh_token\":\"dummy\"}}";
    }
    static void ExpectBlock(Action operation, string marker)
    {
        try { operation(); }
        catch (InvalidOperationException e)
        {
            Check(e.Message.Contains(marker), "Unexpected failure: " + e.Message);
            return;
        }
        throw new Exception("Protection missing: " + marker);
    }
    static void Act(AccountProfile target, Action launch)
    {
        NativeAccountSwitch.TransferAndLaunch(mainDir, AccountProfile.Load().ToDictionary(p => p.Id, Saved),target.Id,recovery, launch);
    }
    static void SecurityTest()
    {
        Check(slots==Path.Combine(root,"test-slots") && mainDir==Path.Combine(root,"test-desktop"),"Isolation failed");
        var first = AccountProfile.Load().Single();
        Directory.CreateDirectory(mainDir);
        File.WriteAllText(mainAuth,Login("first"));
        var second = AccountProfile.Add("Team");
        var secondHome = Saved(second);
        Directory.CreateDirectory(secondHome);
        string file = Path.Combine(secondHome,"auth.json");
        File.WriteAllText(file,Login("second"));
        string protectedFile = file+".dpapi";
        using(NativeAccountSwitch.UseLogin(second,secondHome))
            ExpectBlock(() => NativeAccountSwitch.ProtectSavedLogins(),"任务或查询");
        Check(NativeAccountSwitch.ProtectSavedLogins()==1 && !File.Exists(file) && File.Exists(protectedFile),"Migration");
        Check(File.ReadAllText(mainAuth)==Login("first"),"Main login was touched");
        Check(NativeAccountSwitch.HasSavedLogin(second)&&NativeAccountSwitch.IsSignedIn(second),"Encrypted profile undiscoverable");
        using(NativeAccountSwitch.UseLogin(second,secondHome))
        {
            Check(File.ReadAllText(file)==Login("second"),"Unseal mismatch");
            using(NativeAccountSwitch.UseLogin(second,secondHome)) File.WriteAllText(file,Login("second",1));
            Check(File.Exists(file),"Earlier reader sealed active profile");
            ExpectBlock(() => NativeAccountSwitch.Forget(second),"任务或查询");
        }
        Check(!File.Exists(file),"Lease retained plaintext");
        using(NativeAccountSwitch.UseLogin(second,secondHome)) Check(File.ReadAllText(file)==Login("second",1),"Refreshed data lost");
        var staging = Path.Combine(root,"staging");
        Directory.CreateDirectory(staging);
        string tempAuth = Path.Combine(staging,"auth.json");
        File.WriteAllText(tempAuth,Login("different"));
        ExpectBlock(() => NativeAccountSwitch.CompleteRelogin(second, staging, null, null), "不匹配");
        using(NativeAccountSwitch.UseLogin(second,secondHome)) Check(File.ReadAllText(file)==Login("second",1),"Wrong user changed login");
        File.WriteAllText(tempAuth,Login("second",2));
        NativeAccountSwitch.CompleteRelogin(second, staging, null, null);
        Check(!File.Exists(file),"Re-login exposed protected cache");
        ExpectBlock(() => Act(second,() => { throw new IOException("fixture"); }),"已恢复");
        Check(File.Exists(recovery) && File.ReadAllText(mainAuth)==Login("first"),"Rollback after launch failure");
        Act(second,() => {});
        Check(NativeAccountSwitch.ActiveProfileId()==second.Id && File.ReadAllText(mainAuth)==Login("second",2), "Wrong active after switch");
        Check(!File.Exists(Path.Combine(Saved(first),"auth.json")),"Unencrypted original");
        Act(first,() => {});
        Check(NativeAccountSwitch.ActiveProfileId()==first.Id && File.ReadAllText(mainAuth)==Login("first"),"Switch back");
        NativeAccountSwitch.Forget(second);
        Check(!File.Exists(file)&&!File.Exists(protectedFile),"Removal left cached login");
        Console.WriteLine("PASS: DPAPI migration and concurrent lease lifecycle, refreshed tokens, identity checks, rollback, switching and cleanup");
        var preferences = new QuotaSettings { Threshold = 17, Minutes = 0 };
        preferences.Save();
        Check(QuotaSettings.Load().Minutes==0 && QuotaSettings.Load().Threshold==17,"Settings persistence");
        File.WriteAllText(Path.Combine(slots,"quota-settings.json"),"{bad");
        Check(QuotaSettings.Load().Minutes==10,"Settings recovery");
        Console.WriteLine("PASS: saved custom options, disabled refresh, damaged settings recovery");
    }
    static void DashboardImage(AccountWindow window)
    {
        var panel = (FrameworkElement)window.Content;
        var list = (ListBox)panel.FindName("Accounts");
        var quotas = new[] { "7天 剩 79%", "5小时 剩 84% · 7天 剩 63%", "7天 剩 92%", "7天 剩 9%" };
        var times = new[] { "12-29 16:00", "5小时 12-24 10:30 · 7天 12-29 16:00", "12-28 08:40", "12-28 13:15" };
        for(int i=0;i<list.Items.Count;i++)
        {
            var row = (AccountRow)list.Items[i];
            var usage = new AccountUsage { Identity="demo"+(i+1)+"@example.test", Status=i == 2 ? "plus" : "pro", Summary=quotas[i], ResetTime=times[i], Details="Codex  "+quotas[i]+"\n重置时间  "+times[i] };
            usage.Subscription = (SubscriptionDate)Activator.CreateInstance(typeof(SubscriptionDate), BindingFlags.NonPublic | BindingFlags.Instance, null,
                new object[]{new DateTimeOffset(2027,1,3+i,12,0,0,TimeSpan.Zero),new DateTimeOffset(2026,12,22,8,0,0,TimeSpan.Zero)},null);
            row.SetUsage(usage);
        }
        window.DisplayDetails();
        ((TextBlock)panel.FindName("StatusText")).Text="额度提醒 · 备用 剩 9%";
        var size = new Size(1080,644);
        panel.Measure(size);
        panel.Arrange(new Rect(size));
        panel.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1080,644,96,96,PixelFormats.Pbgra32);
        bitmap.Render(panel);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using(var file = File.Create(Path.Combine(root,"dashboard.png"))) png.Save(file);
    }

    private static int FakeCli(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        if(args[0]=="exec")
        {
            string request = Console.In.ReadToEnd();
            bool followup = string.Join(" ",args).Contains(" resume 67263ef9-65cd-49af-a7be-f8ffdf028176 ");
            if(request!=(followup ? "按类别汇总。" : "帮我检查项目中的待办事项。")) return 5;
            string reply=followup ? "已完成 3 项，另有 2 项待处理。" : "共找到 5 项待办事项。";
            Console.Error.WriteLine("OpenAI Codex (offline test)\n--------\nsession id: 67263ef9-65cd-49af-a7be-f8ffdf028176\n--------\nwarning: example\ncodex\n"+reply+"\ntokens used\n12");
            Console.WriteLine(reply);
            return 0;
        }
        if(args[0]!="app-server") return 6;
        var json = new System.Web.Script.Serialization.JavaScriptSerializer();
        string line;
        while((line=Console.ReadLine())!=null)
        {
            var msg = json.Deserialize<Dictionary<string,object>>(line);
            if(!msg.ContainsKey("id")) continue;
            object id = msg["id"];
            object data = new {};
            if((string)msg["method"]=="account/read")
                data=new {account=new {type="chatgpt",email="demo@example.test",planType="pro"}};
            if((string)msg["method"]=="account/rateLimits/read")
            {
                string mode=Environment.GetEnvironmentVariable("SWITCHER_REVIEW_MODE");
                if(mode!=null)
                {
                    Console.WriteLine(json.Serialize(new {id,error=new {message=mode}}));
                    continue;
                }
                data=new { rateLimits=new { primary=new { usedPercent=88,windowDurationMins=300 } } };
            }
            if((string)msg["method"]=="model/list")
                data=new {data=new[]{new {model="sample",displayName="Demo",isDefault=true,supportedReasoningEfforts=new[]{new {reasoningEffort="low"}},additionalSpeedTiers=new[]{"fast"}}}};
            Console.WriteLine(json.Serialize(new {id,result=data}));
        }
        return 0;
    }
    private static void Render(Forms.Form form,string filename)
    {
        using(var screenshot=new System.Drawing.Bitmap(form.Width,form.Height))
        {
            form.DrawToBitmap(screenshot,new System.Drawing.Rectangle(0,0,form.Width,form.Height));
            screenshot.Save(Path.Combine(root,filename),System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    static async Task TaskTest()
    {
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var profile=AccountProfile.Add("演示账号");
        string path=Path.Combine(Saved(profile),"auth.json");
        Directory.CreateDirectory(Saved(profile));
        File.WriteAllText(path,Login("demo"));
        NativeAccountSwitch.ProtectSavedLogins();
        Check(!File.Exists(path),"Expected protected account");
        foreach(string value in new[]{"401 Unauthorized","timeout",null})
        {
            Environment.SetEnvironmentVariable("SWITCHER_REVIEW_MODE",value);
            var outcome=await Task.Run(()=>CodexClient.ReadUsage(profile));
            if(value=="401 Unauthorized") Check(outcome.Status=="需重新登录","401 hint "+outcome.Status);
            else if(value!=null) Check(outcome.Summary.Contains("查询失败"),"Network failure classification");
            else Check(outcome.Summary.Contains("12%"),"Quota read "+outcome.Summary);
            Check(!File.Exists(path),"Unsealed after quota query");
        }
        Console.WriteLine("PASS: mock CLI quota read, re-login hint and network error handling");
        TaskOptions options;
        using(var dialog=new TaskDialog(profile,"demo@example.test",root){Opacity=0,ShowInTaskbar=false})
        {
            dialog.Show();
            for(int i=0;i<100 && dialog.CatalogLoading==null;i++) await Task.Delay(20);
            await dialog.CatalogLoading;
            foreach(string k in new[]{"models","reasoningEfforts","speedModes"})
            {
                var combo=(Forms.ComboBox)typeof(TaskDialog).GetField(k,flags).GetValue(dialog);
                Check(combo.Items.Count>1,"model choices missing "+k);
                combo.SelectedIndex=combo.Items.Count-1;
            }
            var prompt=(TaskPromptBox)typeof(TaskDialog).GetField("prompt",flags).GetValue(dialog);
            prompt.Text="帮我检查项目中的待办事项。";
            var project=(Forms.TextBox)typeof(TaskDialog).GetField("project",flags).GetValue(dialog);
            project.Text=@"C:\Projects\Example";
            dialog.Refresh();
            Render(dialog,"compose.png");
            options=dialog.Options;
            Check(options.Model.Id=="sample" && options.ReasoningEffort.Id=="low" && options.SpeedMode.Id=="priority","task options");
            dialog.Close();
        }
        using(var task=new TaskWindow(profile,root,"帮我检查项目中的待办事项。","demo@example.test",options){Opacity=0,ShowInTaskbar=false})
        {
            task.Show();
            var chat=(Forms.RichTextBox)typeof(TaskWindow).GetField("chat",flags).GetValue(task);
            var logs=(Forms.TextBox)typeof(TaskWindow).GetField("output",flags).GetValue(task);
            var input=(TaskPromptBox)typeof(TaskWindow).GetField("input",flags).GetValue(task);
            var toggle=task.Controls[0].Controls.OfType<Forms.Button>().First(b=>b.Text=="运行日志");
            foreach(string expected in new[]{"共找到 5 项待办事项。","已完成 3 项，另有 2 项待处理。"})
            {
                if(expected.StartsWith("已完成"))
                {
                    input.Text="按类别汇总。";
                    var msg=Forms.Message.Create(input.Handle,0x100,new IntPtr(13),IntPtr.Zero);
                    Check((bool)typeof(TaskPromptBox).GetMethod("ProcessCmdKey",flags,null,new[]{typeof(Forms.Message).MakeByRefType(),typeof(Forms.Keys)},null).Invoke(input,new object[]{msg,Forms.Keys.Enter}),"Enter submission");
                }
                for(int i=0;i<200;i++)
                {
                    await Task.Delay(30);
                    if(!(bool)typeof(TaskWindow).GetField("running",flags).GetValue(task)&&chat.Text.Contains(expected)) break;
                }
                Check(chat.Text.Split(new[]{expected},StringSplitOptions.None).Length==2 && !chat.Text.Contains("warning"),"Chat content: "+chat.Text+" / "+logs.Text);
                Check(!File.Exists(path),"Unsealed after task");
                toggle.PerformClick();
                Check(logs.Visible && !chat.Visible && logs.Text.Contains("warning"),"Log toggle");
                toggle.PerformClick();
                Check(chat.Visible && !logs.Visible,"Chat toggle");
            }
            task.Refresh();
            await Task.Delay(60);
            Check(chat.ClientSize.Width>150 && chat.ClientSize.Height>70 && chat.Visible && chat.GetPositionFromCharIndex(chat.Text.IndexOf("共找到")).Y>=0,"Chat layout is too small");
            chat.Select(chat.Text.IndexOf("共找到"),2);
            Check(chat.SelectionColor.ToArgb()==TaskTheme.Text.ToArgb(),"Reply color "+chat.SelectionColor);
            chat.Select(chat.Text.IndexOf("Codex"),5);
            Check(chat.SelectionColor.ToArgb()==TaskTheme.Accent.ToArgb(),"Speaker color "+chat.SelectionColor);
            chat.Select(chat.TextLength,0);

            task.Close();
        }
        Console.WriteLine("PASS: model/effort/Fast, two-turn exec and resume, Enter, single replies, log toggle and re-sealing");
    }
    [STAThread]
    public static int Main(string[] argv)
    {
        if(argv.Length>0) return FakeCli(argv);
        Forms.Application.EnableVisualStyles();
        Forms.Application.SetCompatibleTextRenderingDefault(false);
        var app = new Application();
        System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
        try { SecurityTest(); } catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        var profiles = new[] { "个人", "工作", "研究", "备用" }.Select((name,i) => new AccountProfile(name,Path.Combine(root,"demo"+i))).ToArray();
        var window = new AccountWindow(profiles, @"C:\Projects\Example", profiles[0].Id);
        window.ShowInTaskbar = true;
        window.Opacity = 0;
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var icon = (Forms.NotifyIcon)typeof(AccountWindow).GetField("trayIcon", flags).GetValue(window);
        var menu = icon.ContextMenuStrip;
        bool disposed = false;
        icon.Disposed += (s,e) => disposed=true;
        var tasks = (List<TaskWindow>)typeof(AccountWindow).GetField("taskWindows",flags).GetValue(window);
        app.DispatcherUnhandledException += (s,e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            Environment.Exit(2);
        };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(35) };
        timeout.Tick += (s,e) => { Console.Error.WriteLine("Timed out"); Environment.Exit(3); };
        timeout.Start();
        window.ContentRendered += async (s,e) =>
        {
            if (result != 1) return;
            result = 4;
            await TaskTest();
            DashboardImage(window);
            menu.Opacity=0;
            menu.Show(new System.Drawing.Point(0,0));
            Check(menu.Visible,"Opening canceled");
            menu.Close();
            Check(menu.Items.Count==11 && menu.Items[3].Text.Contains("个人") && menu.Items[3].Text.Contains("79%") && !menu.Items[3].Enabled && menu.Items[4].Enabled,"Tray account menu");
            menu.Show(new System.Drawing.Point(0,0));
            Check(menu.Visible,"Second opening canceled");
            menu.Close();
            Check(menu.Items.Count==11,"Tray duplicate items");
            var alerts = (HashSet<string>)typeof(AccountWindow).GetField("alerted",flags).GetValue(window);
            Func<string,Task> simulate = value => window.RefreshUsage(p => Task.FromResult(new AccountUsage { Status="pro",Summary=p.Name=="备用"?value:"7天 剩 50%" }));
            await simulate("7天 剩 10%");
            Check(alerts.Count==1,"Threshold");
            await simulate("查询失败");
            Check(alerts.Count==1,"Transient failure rearmed warning");
            await simulate("7天 剩 35%");
            Check(alerts.Count==0,"Reset alert");
            await simulate("7天 剩 90% · 5小时 剩 8%");
            Check(alerts.Count==1,"Minimum across limits");
            Console.WriteLine("PASS: tray ordering, current item, remaining quota, reminder threshold, backoff and reset");
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            Check(!icon.Visible && IsWindowVisible(hwnd),"initial state");
            SendMessage(hwnd,0x112,new IntPtr(0xF020),IntPtr.Zero);
            await Task.Delay(150);
            Check(icon.Visible && icon.Icon != null && !window.IsVisible && !IsWindowVisible(hwnd),"Minimize did not hide the main window");
            var click = typeof(Forms.NotifyIcon).GetMethod("OnMouseClick",flags);
            click.Invoke(icon,new object[] {new Forms.MouseEventArgs(Forms.MouseButtons.Left,1,1,1,0)});
            await Task.Delay(120);
            Check(!icon.Visible && IsWindowVisible(hwnd) && window.WindowState == WindowState.Normal,"Left click restore failed");
            Console.WriteLine("PASS: system minimize, taskbar hidden, tray left-click restore");
            window.WindowState = WindowState.Maximized;
            await Task.Delay(120);
            window.WindowState = WindowState.Minimized;
            await Task.Delay(120);
            Check(icon.Visible && !window.IsVisible, "second minimize");
            menu.Items[0].PerformClick();
            await Task.Delay(120);
            Check(!icon.Visible && window.IsVisible && window.WindowState == WindowState.Maximized, "Maximized restore failed.");
            Console.WriteLine("PASS: maximized window restore from tray menu");
            window.WindowState = WindowState.Normal;
            var other = new Forms.Form { Opacity = 0, ShowInTaskbar = true };
            other.Show(new TestOwner { Handle = hwnd });
            await Task.Delay(150);
            window.WindowState = WindowState.Minimized;
            await Task.Delay(120);
            tasks.Add(null);
            menu.Items[menu.Items.Count-1].PerformClick();
            await Task.Delay(120);
            Check(window.IsVisible && !disposed && !icon.Visible, "Exit guard failed to restore the window");
            Check(IsWindowVisible(other.Handle), "Owned task window was not restored");
            other.Close();
            tasks.Clear();
            Console.WriteLine("PASS: exit guard when task window is open");
            window.WindowState = WindowState.Minimized;
            await Task.Delay(120);
            menu.Items[menu.Items.Count-1].PerformClick();
            Check(disposed && menu.IsDisposed, "tray resources were not released");
            Console.WriteLine("PASS: tray exit, icon and menu disposed");
            result = 0;
        };
        app.Run(window);
        return result;
    }
}

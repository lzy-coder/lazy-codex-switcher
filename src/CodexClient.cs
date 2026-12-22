using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class AccountUsage
{
    internal string Status;
    internal string Identity;
    internal string Summary;
    internal string ResetTime;
    internal string Details;
    internal SubscriptionDate Subscription;
}

internal class TaskOption
{
    internal readonly string Id;
    internal readonly string DisplayName;
    internal readonly string Description;

    internal TaskOption(string id, string displayName, string description = null)
    {
        Id = id;
        DisplayName = displayName;
        Description = description;
    }

    public override string ToString()
    {
        return DisplayName;
    }
}

internal sealed class TaskModel : TaskOption
{
    internal readonly TaskOption[] ReasoningEfforts;
    internal readonly TaskOption[] SpeedModes;

    internal TaskModel(string id, string displayName, TaskOption[] reasoningEfforts, TaskOption[] speedModes)
        : base(id, displayName)
    {
        ReasoningEfforts = reasoningEfforts;
        SpeedModes = speedModes;
    }
}

internal sealed class TaskCatalog
{
    internal readonly IReadOnlyList<TaskModel> Models;
    internal readonly TaskModel DefaultModel;

    internal TaskCatalog(IReadOnlyList<TaskModel> models, TaskModel defaultModel)
    {
        Models = models;
        DefaultModel = defaultModel;
    }
}

internal sealed class TaskOptions
{
    internal readonly TaskOption Model;
    internal readonly TaskOption ReasoningEffort;
    internal readonly TaskOption SpeedMode;

    internal TaskOptions(TaskOption model, TaskOption reasoningEffort, TaskOption speedMode)
    {
        Model = model;
        ReasoningEffort = reasoningEffort;
        SpeedMode = speedMode;
    }
}

internal static class CodexClient
{
    private sealed class LoginRequiredException : InvalidOperationException
    {
        internal LoginRequiredException() : base("登录需要更新，请选中该账号并点击「重新登录」。") { }
    }

    // The built-in OpenAI provider keeps its WebSocket setting even when the config accepts an override.
    private const string TaskProviderOptions =
        "-c model_provider=lazy_https -c model_providers.lazy_https.name=OpenAI-HTTPS " +
        "-c model_providers.lazy_https.requires_openai_auth=true -c model_providers.lazy_https.supports_websockets=false";

    private static readonly Regex TaskValue = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._:/-]*\z",
        RegexOptions.CultureInvariant);

    internal static async Task<AccountUsage> ReadUsage(AccountProfile profile)
    {
        var usage = new AccountUsage { Status = "未登录" };
        if (profile.DirectoryPath != null && !Directory.Exists(Path.Combine(profile.DirectoryPath, "codex-home")))
            return usage;
        try
        {
            string loginHome = NativeAccountSwitch.LoginHome(profile);
            using (NativeAccountSwitch.UseLogin(profile, loginHome))
            using (var rpc = new AccountRpc(profile, loginHome: loginHome))
            {
                var account = await rpc.ReadAccount();
                if (account == null)
                    return usage;
                if (Field(account, "type") != "chatgpt")
                {
                    usage.Status = "非 ChatGPT 登录";
                    return usage;
                }

                usage.Status = Field(account, "planType") ?? "已登录";
                usage.Identity = AccountIdentity(account);
                usage.Subscription = SubscriptionDate.Read(profile, Field(account, "email"));
                var quota = await rpc.Call("account/rateLimits/read", null);
                var buckets = ObjectField(quota, "rateLimitsByLimitId");
                var primary = ObjectField(quota, "rateLimits");
                usage.Summary = Bucket(primary, false);
                usage.ResetTime = ResetSummary(primary);
                var details = new List<string>();
                if (buckets != null && buckets.Count > 0)
                {
                    foreach (var bucket in buckets.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                    {
                        var data = bucket.Value as Dictionary<string, object>;
                        details.Add((Field(data, "limitName") ?? bucket.Key) + "  " + Bucket(data, true));
                    }
                }
                else
                {
                    details.Add(Bucket(primary, true));
                }
                usage.Details = string.Join(Environment.NewLine, details);
                return usage;
            }
        }
        catch (LoginRequiredException error)
        {
            usage.Status = "需重新登录";
            usage.Summary = "请重新登录";
            usage.Details = error.Message;
            return usage;
        }
        catch
        {
            usage.Summary = "查询失败，可刷新重试";
            if (string.IsNullOrEmpty(usage.Identity))
                usage.Status = "状态未知";
            return usage;
        }
    }

    internal static async Task<string> VerifyChatGpt(AccountProfile profile, string loginHome)
    {
        using (var rpc = new AccountRpc(profile, loginHome: loginHome))
        {
            var account = await rpc.ReadAccount();
            if (Field(account, "type") != "chatgpt")
                throw new InvalidOperationException("请先在所选账号的 Codex 窗口完成 ChatGPT 登录，再下发任务。");
            return AccountIdentity(account);
        }
    }

    internal static async Task BrowserLogin(AccountProfile profile, string staging, CancellationToken cancellation)
    {
        using (var rpc = new AccountRpc(profile, staging, "-c model_provider=openai -c cli_auth_credentials_store=file", staging))
        {
            await rpc.Initialize();
            cancellation.ThrowIfCancellationRequested();
            var result = await rpc.Call("account/login/start", new { type = "chatgpt" });
            string id = Field(result, "loginId");
            Uri url;
            if (string.IsNullOrEmpty(id) || !Uri.TryCreate(Field(result, "authUrl"), UriKind.Absolute, out url) ||
                url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.Host != "auth.openai.com")
                throw new InvalidOperationException("Codex 没有返回可用的官方登录地址。");
            cancellation.ThrowIfCancellationRequested();
            using (Process browser = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })) { }
            await rpc.WaitForLogin(id, cancellation);
        }
    }

    private static string AccountIdentity(Dictionary<string, object> account)
    {
        string identity = string.Join(" · ", new[] { Field(account, "email"), Field(account, "workspaceName") }
            .Where(value => !string.IsNullOrEmpty(value)));
        return identity.Length == 0 ? null : identity;
    }

    internal static async Task<TaskCatalog> ReadTaskCatalog(AccountProfile profile, string directory,
        string expectedIdentity)
    {
        string loginHome = NativeAccountSwitch.LoginHome(profile);
        using (NativeAccountSwitch.UseLogin(profile, loginHome))
        using (var rpc = new AccountRpc(profile, directory, TaskProviderOptions, loginHome))
        {
            var account = await rpc.ReadAccount();
            if (Field(account, "type") != "chatgpt" ||
                (!string.IsNullOrEmpty(expectedIdentity) && AccountIdentity(account) != expectedIdentity))
                throw new InvalidOperationException("无法确认所选账号的登录身份。");

            var models = new List<TaskModel>();
            TaskModel catalogDefault = null;
            var known = new HashSet<string>(StringComparer.Ordinal);
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string cursor = null;
            do
            {
                var response = await rpc.Call("model/list", new { limit = 100, includeHidden = false, cursor });
                object entries;
                if (response == null || !response.TryGetValue("data", out entries) || !(entries is IEnumerable))
                    throw new InvalidOperationException("Codex 返回的模型列表格式无效。");
                foreach (var item in ((IEnumerable)entries).OfType<Dictionary<string, object>>())
                {
                    string id = Field(item, "model");
                    if (id == null || !TaskValue.IsMatch(id) || !known.Add(id))
                        continue;
                    string name = Field(item, "displayName");
                    var model = new TaskModel(id, string.IsNullOrWhiteSpace(name) ? id : name,
                        ReadReasoningEfforts(item), ReadSpeedModes(item));
                    models.Add(model);
                    object isDefault;
                    if (item.TryGetValue("isDefault", out isDefault) && Equals(isDefault, true))
                        catalogDefault = model;
                }
                cursor = Field(response, "nextCursor");
            } while (!string.IsNullOrEmpty(cursor) && cursors.Add(cursor));

            try
            {
                var response = await rpc.Call("config/read", new { cwd = directory, includeLayers = false });
                var config = ObjectField(response, "config");
                string configuredModel = Field(config, "model");
                var defaultModel = string.IsNullOrEmpty(configuredModel) ? catalogDefault
                    : models.FirstOrDefault(model => model.Id == configuredModel);
                return new TaskCatalog(models, defaultModel);
            }
            catch (Exception)
            {
                // Older app servers can still provide model-specific options for explicit selections.
                return new TaskCatalog(models, null);
            }
        }
    }

    private static TaskOption[] ReadReasoningEfforts(Dictionary<string, object> model)
    {
        return ArrayItems(model, "supportedReasoningEfforts").OfType<Dictionary<string, object>>()
            .Select(item => new { Id = Field(item, "reasoningEffort"), Description = Field(item, "description") })
            .Where(item => item.Id != null && TaskValue.IsMatch(item.Id))
            .Select(item => new TaskOption(item.Id, item.Id == "xhigh" ? "Extra High" :
                char.ToUpperInvariant(item.Id[0]) + item.Id.Substring(1), item.Description))
            .ToArray();
    }

    private static TaskOption[] ReadSpeedModes(Dictionary<string, object> model)
    {
        var tiers = new List<TaskOption> { new TaskOption("default", "Standard") };
        foreach (var item in ArrayItems(model, "serviceTiers").OfType<Dictionary<string, object>>())
        {
            string id = Field(item, "id");
            string name = Field(item, "name");
            if (id != null && TaskValue.IsMatch(id) && id != "default")
                tiers.Add(new TaskOption(id, string.IsNullOrWhiteSpace(name) ? id : name, Field(item, "description")));
        }
        if (tiers.Count == 1)
        {
            foreach (string tier in ArrayItems(model, "additionalSpeedTiers").OfType<string>())
            {
                if (tier == "fast" || tier == "priority")
                    tiers.Add(new TaskOption("priority", "Fast"));
                else if (tier == "ultrafast")
                    tiers.Add(new TaskOption("ultrafast", "Ultrafast"));
            }
        }
        return tiers.GroupBy(tier => tier.Id, StringComparer.Ordinal).Select(group => group.First()).ToArray();
    }

    private static IEnumerable<object> ArrayItems(Dictionary<string, object> data, string key)
    {
        object entry;
        return data.TryGetValue(key, out entry) && entry is IEnumerable
            ? ((IEnumerable)entry).Cast<object>() : Enumerable.Empty<object>();
    }

    internal static ProcessStartInfo ConfigureTask(AccountProfile profile, string directory, TaskOptions options,
        string loginHome, Guid? sessionId)
    {
        string model = options.Model.Id;
        string effort = options.ReasoningEffort.Id;
        string speed = options.SpeedMode.Id;
        if (new[] { model, effort, speed }.Any(value => value != null && !TaskValue.IsMatch(value)))
            throw new ArgumentException("模型、推理强度或速度模式的 ID 格式无效。", "options");

        return Configure(profile,
            "exec --sandbox workspace-write --skip-git-repo-check --color never " +
            TaskProviderOptions + (model == null ? "" : " -m " + model) +
            (effort == null ? "" : " -c model_reasoning_effort='" + effort + "'") +
            (speed == null ? "" : " -c service_tier='" + speed + "'") +
            (sessionId.HasValue ? " resume " + sessionId.Value.ToString("D") : "") + " -",
            directory, loginHome);
    }

    internal static ProcessStartInfo Configure(AccountProfile profile, string args, string directory, string loginHome = null)
    {
        var info = new ProcessStartInfo
        {
            FileName = FindCli(),
            Arguments = args,
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string key in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_BASE_URL" })
            info.EnvironmentVariables.Remove(key);
        loginHome = loginHome ?? NativeAccountSwitch.LoginHome(profile);
        info.EnvironmentVariables["CODEX_HOME"] = loginHome;
        if (!string.Equals(loginHome, NativeAccountSwitch.MainHome, StringComparison.OrdinalIgnoreCase))
            info.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
        return info;
    }

    private static string FindCli()
    {
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenAI", "Codex", "bin");
        if (Directory.Exists(cache))
        {
            string cli = Directory.EnumerateDirectories(cache)
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .Select(directory => Path.Combine(directory, "codex.exe"))
                .FirstOrDefault(File.Exists);
            if (cli != null)
                return cli;
        }
        foreach (string path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = path.Trim().Trim('"');
            if (Path.IsPathRooted(directory))
            {
                string cli = Path.Combine(directory, "codex.exe");
                if (File.Exists(cli))
                    return cli;
            }
        }
        throw new FileNotFoundException("未找到 Codex CLI。先打开一次 Codex 桌面端，或安装官方 Codex CLI。");
    }

    private static string Bucket(Dictionary<string, object> bucket, bool showReset)
    {
        if (bucket == null)
            return "配额未返回";
        var windows = QuotaWindows(bucket)
            .Select(window => Window(window, showReset))
            .ToList();
        if (Field(bucket, "rateLimitReachedType") != null)
            windows.Add("已触及用量限制");
        return windows.Count == 0 ? "配额未返回" : string.Join(" · ", windows);
    }

    private static string Window(Dictionary<string, object> window, bool showReset)
    {
        long used;
        TryInteger(window, "usedPercent", out used);
        string remaining = WindowDuration(window) + " 剩 " + Math.Max(0, Math.Min(100, 100 - used)) + "%";
        string reset = showReset ? FormatResetTime(window) : null;
        if (reset != null)
            remaining += "（" + reset + " 重置）";
        return remaining;
    }

    private static IEnumerable<Dictionary<string, object>> QuotaWindows(Dictionary<string, object> bucket)
    {
        long used;
        return new[] { ObjectField(bucket, "primary"), ObjectField(bucket, "secondary") }
            .Where(window => TryInteger(window, "usedPercent", out used));
    }

    private static string ResetSummary(Dictionary<string, object> bucket)
    {
        var windows = QuotaWindows(bucket).ToList();
        if (windows.All(window => FormatResetTime(window) == null))
            return null;
        if (windows.Count == 1)
            return FormatResetTime(windows[0]);
        return string.Join(" · ", windows.Select(window => WindowDuration(window) + " " + (FormatResetTime(window) ?? "—")));
    }

    private static string WindowDuration(Dictionary<string, object> window)
    {
        long minutes;
        if (!TryInteger(window, "windowDurationMins", out minutes) || minutes <= 0)
            return "当前窗口";
        return minutes % 1440 == 0 ? (minutes / 1440) + "天"
            : minutes % 60 == 0 ? (minutes / 60) + "小时" : minutes + "分钟";
    }

    private static string FormatResetTime(Dictionary<string, object> window)
    {
        long resets;
        return TryInteger(window, "resetsAt", out resets) && resets > 0 && resets < 253400000000L
            ? DateTimeOffset.FromUnixTimeSeconds(resets).ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
            : null;
    }

    private static bool TryInteger(Dictionary<string, object> data, string key, out long value)
    {
        return long.TryParse(Field(data, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static string Field(Dictionary<string, object> data, string key)
    {
        object entry;
        return data != null && data.TryGetValue(key, out entry) && entry != null
            ? Convert.ToString(entry, CultureInfo.InvariantCulture) : null;
    }

    private static Dictionary<string, object> ObjectField(Dictionary<string, object> data, string key)
    {
        object entry;
        return data != null && data.TryGetValue(key, out entry) ? entry as Dictionary<string, object> : null;
    }

    private sealed class AccountRpc : IDisposable
    {
        private readonly Process server;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private int requestId;

        internal AccountRpc(AccountProfile profile, string directory = null, string providerOptions = "-c model_provider=openai",
            string loginHome = null)
        {
            var info = Configure(profile, "app-server --listen stdio:// " + providerOptions,
                directory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), loginHome);
            server = Process.Start(info);
            server.ErrorDataReceived += (sender, args) => { };
            server.BeginErrorReadLine();
        }

        internal async Task Initialize()
        {
            await Call("initialize", new { clientInfo = new { name = "local_account_switcher", version = "0.2.0" } });
            await server.StandardInput.WriteLineAsync("{\"method\":\"initialized\"}");
        }

        internal async Task WaitForLogin(string id, CancellationToken cancellation)
        {
            var deadline = Task.Delay(TimeSpan.FromMinutes(5), cancellation);
            while (true)
            {
                var read = server.StandardOutput.ReadLineAsync();
                if (await Task.WhenAny(read, deadline) != read)
                {
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException("登录超时，请重试。");
                }
                string line = await read;
                if (line == null)
                    throw new InvalidOperationException("Codex 登录进程已结束，请重试。");
                var message = json.Deserialize<Dictionary<string, object>>(line);
                var data = ObjectField(message, "params");
                if (Field(message, "method") != "account/login/completed" || Field(data, "loginId") != id)
                    continue;
                object success;
                if (data.TryGetValue("success", out success) && Equals(success, true))
                    return;
                throw new InvalidOperationException("登录没有完成，请重试。");
            }
        }

        internal async Task<Dictionary<string, object>> ReadAccount()
        {
            await Initialize();
            var current = await Call("account/read", new { refreshToken = false });
            return ObjectField(current, "account");
        }

        internal async Task<Dictionary<string, object>> Call(string method, object parameters)
        {
            int id = ++requestId;
            var payload = new Dictionary<string, object> { { "id", id }, { "method", method } };
            if (parameters != null)
                payload["params"] = parameters;
            await server.StandardInput.WriteLineAsync(json.Serialize(payload));
            var timeout = Task.Delay(TimeSpan.FromSeconds(15));
            while (true)
            {
                Task<string> read = server.StandardOutput.ReadLineAsync();
                if (await Task.WhenAny(read, timeout) != read)
                    throw new TimeoutException("Codex 账号查询超时。");
                string line = await read;
                if (line == null)
                    throw new InvalidOperationException("Codex 账号查询提前结束。");
                var message = json.Deserialize<Dictionary<string, object>>(line);
                if (Field(message, "id") != id.ToString(CultureInfo.InvariantCulture))
                    continue;
                if (message.ContainsKey("error"))
                {
                    var error = ObjectField(message, "error");
                    if ((method == "account/read" || method == "account/rateLimits/read") &&
                        (Field(error, "code") == "401" || Regex.IsMatch(Field(error, "message") ?? "",
                            @"\b(401|unauthorized|invalid_grant|(?:refresh_)?token_(expired|revoked|reused))\b",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
                        throw new LoginRequiredException();
                    throw new InvalidOperationException("Codex 未能完成账号查询。");
                }
                return ObjectField(message, "result");
            }
        }

        public void Dispose()
        {
            try
            {
                server.StandardInput.Close();
                if (!server.WaitForExit(700))
                {
                    server.Kill();
                    server.WaitForExit(2000);
                }
            }
            catch (InvalidOperationException) { }
            finally { server.Dispose(); }
        }
    }
}

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher;

record Account(string Session, string User, string Workspace, string Name, bool Current)
{
    public bool Stored { get; init; }
}

// Only Codex selects official accounts and refreshes their login.
sealed class Codex : IDisposable
{
    readonly Process service;
    readonly CancellationTokenSource deadline = new();
    int serial;

    public Codex(string cli, string home, string? scratch = null, bool previewDefault = false)
    {
        var start = new ProcessStartInfo(cli, previewDefault ? "app-server -c model_provider='openai'" : "app-server") {
            WorkingDirectory = home, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardInputEncoding = new System.Text.UTF8Encoding(false)
        };
        start.Environment["CODEX_HOME"] = home;
        // Account and provider queries need no access to the live thread index.
        start.Environment["CODEX_SQLITE_HOME"] = scratch == null
            ? Projects.Index(home) : Directory.CreateDirectory(scratch).FullName;
        service = Process.Start(start)!;
        service.BeginErrorReadLine();
        try
        {
            var init = Call("initialize", new { clientInfo = new { name = "switcher", version = "1" },
                capabilities = new { experimentalApi = true } });
            if (!string.Equals(Path.GetFullPath((string)init["codexHome"]!), home, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Codex 使用了其他工作区。");
            service.StandardInput.WriteLine("""{"method":"initialized","params":{}}""");
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        service.StandardInput.Close();
        if (!service.WaitForExit(2000)) { service.Kill(); service.WaitForExit(); }
        service.Dispose();
        deadline.Dispose();
    }

    JsonNode Call(string method, object args)
    {
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        service.StandardInput.WriteLine(JsonSerializer.Serialize(new { id = ++serial, method, @params = args }));
        while (service.StandardOutput.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult() is { } line)
        {
            var message = JsonNode.Parse(line)!;
            if (message["id"]?.ToString() == serial.ToString() && message["method"] == null)
                return message["result"] ?? throw new IOException($"Codex 暂时无法执行 {method}。");
        }
        throw new IOException("Codex 本地服务已退出。");
    }

    public Account[] Accounts()
    {
        var list = Call("accountSession/list", new { refreshWorkspaceMetadata = false });
        return (from s in list["sessions"]!.AsArray()
                where s!["userId"] != null && ((bool)s["isActive"]! || (bool?)list["supportsChatgptAccountSwitching"] == true)
                from w in s["workspaces"]!.AsArray()
                let selected = (string?)s["selectedWorkspaceAccountId"] == (string?)w!["accountId"]
                where (bool?)w!["isDeactivated"] != true && ((bool?)w["canAccessWithSession"] ?? selected)
                select new Account((string)s["sessionId"]!, (string)s["userId"]!, (string)w["accountId"]!,
                    $"{s["email"] ?? s["displayName"] ?? "官方账号"} · {w["name"] ?? w["kind"] ?? w["accountId"]}",
                    (bool)s["isActive"]! && selected)).ToArray();
    }

    static bool Matches(JsonNode info, Account target) => (string?)info["account"]?["type"] == "chatgpt" && (string?)info["userId"] == target.User &&
            (string?)info["workspaceRouting"]?["chatgptAccountId"] == target.Workspace;

    public void Select(Account target)
    {
        bool IsTarget(Account a) => a.Session == target.Session && a.User == target.User && a.Workspace == target.Workspace;
        if (!Accounts().Any(IsTarget)) throw new IOException("目标账号已不可用，请在 Codex 中核对登录。");
        var change = Call("accountSession/switch", new {
            sessionId = target.Session, accountId = target.Workspace, allowBrowserLogin = false });
        if (change["sessions"] == null || !Matches(Call("account/read", new { refreshToken = false }), target) ||
            !Accounts().Any(a => a.Current && IsTarget(a)))
            throw new IOException("请在 Codex 中完成官方账号授权。");
    }

    public string? Verify(Api? target, bool requireFile = false, Account? owner = null)
    {
        var config = Call("config/read", new { })["config"]!;
        var providers = Call("modelProvider/list", new { });
        var actual = providers["data"]!.AsArray().SingleOrDefault(p => (string?)p!["id"] == "openai");
        if ((string?)providers["defaultProviderId"] != "openai" || actual == null ||
            (string?)actual["baseUrl"] != target?.Url || (string?)config["openai_base_url"] != target?.Url)
            throw new IOException("Codex 读回的服务地址与目标不一致。");
        if ((requireFile || target != null) && ((string?)config["cli_auth_credentials_store"] != "file" ||
            (string?)config["forced_login_method"] != (target == null ? null : "api") || config["forced_chatgpt_workspace_id"] != null))
            throw new IOException("Codex 的登录存储或工作区限制与文件切换不兼容。");
        var info = Call("account/read", new { refreshToken = false });
        if (owner != null && !Matches(info, owner)) throw new IOException("未确认原官方账号和工作区，请在 Codex 核对登录。");
        string? kind = (string?)info["account"]?["type"];
        if (target != null && kind != "apiKey") throw new IOException("Codex 未使用 API 密钥登录。");
        return kind;
    }
}

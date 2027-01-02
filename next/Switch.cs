using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Switcher;

sealed partial class Switch(string home, string data, string cli, string? appId, bool demo = false)
{
    public readonly Connections Apis = new(home, data);
    Profiles? profiles;
    public Profiles Profiles => profiles ??= new(home, data, Apis);
    public string ImportNotice { get; set; } = "";
    readonly Projects projects = new(home, data);
    string HistoryConsent => Path.Combine(data, "portable-history.enabled");
    public bool AutoHistory
    {
        get => File.Exists(HistoryConsent);
        set
        {
            var old = LocalFile.Read(HistoryConsent);
            if (value != (old != null)) LocalFile.Replace(HistoryConsent, old, value ? [] : null);
        }
    }

    string PrepareProjects(Account? owner, bool api, string? previous, bool scan = false,
        string scope = "all", bool infer = false, bool trust = false)
    {
        var id = DesktopState.Owner(owner);
        string note;
        try { note = scope == "projects" ? "" : DesktopState.Prepare(home, data, previous, api ? null : id, scan); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or
            JsonException or CryptographicException or UnauthorizedAccessException)
        { note = " 桌面状态检查未完成，请核对后重试。"; }
        try { return note + projects.Apply(api, owner, scan, scope, infer, trust); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or
            JsonException or InvalidDataException or CryptographicException or UnauthorizedAccessException or InvalidCastException)
        { return note + " 项目显示未更新，原聊天未移动。请解除占用或核对项目后重新应用。"; }
    }
    readonly Settings config = new(home);
    public bool Demo => demo;
    readonly string auth = Path.Combine(home, "auth.json");
    public string? Active
    {
        get
        {
            var text = config.Read();
            return Settings.Active(text) ?? Profiles.Recognize(text).Source?.Id ?? (Apis.Away ? "pending" : null);
        }
    }
    Codex Service(bool previewDefault = false) => new(cli, home, Path.Combine(data, "probe"), previewDefault);
    public string Description()
    {
        try
        {
            var text = config.Read();
            if (Active is not { } id) { Settings.Plan(text, null); return Settings.UsesDefault(text) ? "默认服务" : "自定义服务，切换后使用 openai"; }
            var api = Apis.Read(id);
            if (Profiles.Recognize(text).Source is { } relay && api.Url == relay.Url) return api.ToString();
            if (Apis.Away && Settings.Matches(text, api) && LocalFile.Read(auth) is { } live)
            {
                var bytes = api.Open(home);
                try { if (LocalFile.Equal(live, bytes)) return api.ToString(); }
                finally { CryptographicOperations.ZeroMemory(bytes); CryptographicOperations.ZeroMemory(live); }
            }
        }
        catch { }
        return "配置或登录已变化，请核对后返回官方";
    }

    public Account[] Accounts()
    {
        if (Apis.Saved is { } saved) return Profiles.Merge(Apis.Unseal(saved).Accounts);
        if (Profiles.Recognize(config.Read()).Back is { } legacy) return Profiles.Merge(legacy.Accounts);
        if (Active != null) throw new IOException("缺少返回官方所需的登录备份。");
        if (Demo) return [new("demo", "local", "A", "演示账号 A", true)];
        using var server = Service(!Settings.UsesDefault(config.Read()));
        return Profiles.Merge(server.Accounts());
    }

    public string Use(Api? target, Account? account = null, Func<bool>? confirmCompactions = null, bool portable = true)
    {
        using var gate = File.Open(Path.Combine(data, "switch.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (Interrupted) throw new IOException("上次切换中断，请先点“回到上个连接”。");
        bool closed = false, launching = false;
        if (target != null) target = Apis.Read(target.Id);
        byte[]? keyFile = target?.Open(home);
        try
        {
            string? before = config.Read();
            var saved = Apis.Saved;
            var (relay, legacy) = Profiles.Recognize(before);
            var back = saved == null ? legacy : Apis.Unseal(saved);
            bool local = account is { Stored: true, Current: false };
            if (back != null && account is { Current: true } &&
                !back.Accounts.Any(a => a.Current && DesktopState.Owner(a) == DesktopState.Owner(account)))
                throw new IOException("原官方账号已变化，请刷新后重新选择。");
            string? Plan(string? text) => Settings.Plan(relay == null ? text :
                Settings.Detach(text ?? throw new IOException("旧版服务配置已变化，请刷新。"), relay.Url, relay.Catalog), target, back != null || local);
            if (back == null && Settings.Active(before) != null)
                throw new IOException("缺少返回官方所需的登录备份，已保留当前配置。");
            var overrides = new[] { "OPENAI_API_KEY", "OPENAI_BASE_URL", "CODEX_ACCESS_TOKEN", "CODEX_API_KEY" }
                .Where(k => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k))).ToArray();
            if (!Demo && overrides.Length != 0)
                throw new IOException($"检测到环境变量覆盖 {string.Join("、", overrides)}，请先核对并清除后重试。");
            if (Plan(before) != before) config.CheckWritable();
            if (appId != null && back != null) RequireKnownLogin(before, back);
            if (File.Exists(auth) && (back != null || target != null || local)) LocalFile.Check(auth);
            using var maintenance = Maintenance.Begin(appId == null ? data :
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (appId != null)
            {
                CloseDesktop();
                closed = true;
                var latest = config.Read();
                if (Settings.Active(latest) != Settings.Active(before)) throw new IOException("当前连接已更改，请刷新。");
                before = latest;
            }
            string? after = Plan(before);
            if (local)
            {
                // A native session always wins over an older imported snapshot.
                var fresh = Accounts().SingleOrDefault(a => DesktopState.Owner(a) == DesktopState.Owner(account))
                    ?? throw new IOException("官方账号已变化，请刷新。");
                account = fresh;
                local = fresh.Stored && !fresh.Current;
            }
            bool changed = target != null ? target.Id != (Settings.Active(before) ?? relay?.Id) :
                back != null || account is { Current: false };
            Account? owner = account;
            string? previous = null;
            bool confirmed = false;
            if (target != null || back != null || local)
            {
                var outgoing = Change(before, after, target, keyFile, saved, back, account);
                if (back == null) previous = DesktopState.Owner(outgoing);
                owner ??= outgoing;
                confirmed = target == null && owner != null;
            }
            else if (!Demo)
            {
                using var server = Service(!Settings.UsesDefault(before));
                var kind = server.Verify(null, owner: account is { Current: true } ? account : null);
                var current = kind == "chatgpt" ? server.Accounts().SingleOrDefault(a => a.Current) : null;
                previous = DesktopState.Owner(current);
                if (account is { Current: false } && current == null) throw new IOException("未找到可返回的原官方账号。");
                var prior = LocalFile.Read(auth);
                Stage(before, prior, saved, after, prior, saved, account, changed ? current : null);
                if (before != after) config.Replace(before, after);
                if (account is { Current: false }) server.Select(account);
                owner ??= current;
                confirmed = account != null || kind == "chatgpt";
            }
            string history = "";
            if (target != null || confirmed || Demo)
            {
                history = Replay.Prepare(home, data, owner, confirmCompactions, portable);
                history += PrepareProjects(owner, target != null, previous);
            }
            launching = true;
            var started = OpenDesktop(true);
            if (Interrupted) Finish(changed);
            if (appId == null) return "隔离配置已核验。" + history;
            return (target == null && !confirmed
                ? "已恢复默认服务，请在 Codex 中核对或完成官方登录。"
                : "已核验本机配置和登录类型。") + started + history;
        }
        catch (Exception failure)
        {
            if (!closed && !Interrupted) throw;
            string reason = failure is IOException or InvalidDataException ? failure.Message : "未确认目标连接。";
            try
            {
                if (launching && appId != null) CloseDesktop(false);
                if (Interrupted) RestoreConnection(ReadConnection(Pending), true);
            }
            catch (Exception e)
            {
                var hint = e is IOException ? e.Message : "恢复记录已保留。";
                throw new IOException($"切换未完成。{hint} 请正常退出 Codex 后点“回到上个连接”。", failure);
            }
            throw new IOException($"切换失败。{reason} 已回到原连接。" + OpenDesktop(false), failure);
        }
        finally { if (keyFile != null) CryptographicOperations.ZeroMemory(keyFile); }
    }

    byte[]? RequireKnownLogin(string? text, ReturnLogin back)
    {
        var login = LocalFile.Read(auth);
        if (!back.Owns(login) && !(Settings.Active(text) == null && LocalFile.Equal(login, back.Original)))
            throw new IOException("登录文件已在助手外改变，未覆盖新登录。");
        return login;
    }

    Account? Change(string? before, string? after, Api? target, byte[]? keyFile, byte[]? saved, ReturnLogin? back, Account? requested)
    {
        var local = requested is { Stored: true, Current: false } ? requested : null;
        if (back == null)
        {
            using var server = Service(!Settings.UsesDefault(before));
            var accounts = Demo ? Accounts() : server.Accounts();
            var owner = accounts.SingleOrDefault(a => a.Current);
            var kind = server.Verify(null, requireFile: true, owner: Demo ? null : owner);
            if (!Demo && (kind == null ? File.Exists(auth) : kind != "chatgpt" || owner == null))
                throw new IOException("请先在 Codex 核对当前官方登录。");
            back = new(LocalFile.Read(auth), accounts, []);
            if (kind != null && back.Original == null) throw new IOException("未找到可保存的文件登录。");
        }

        var prior = RequireKnownLogin(before, back);
        if (local != null) Profiles.Remember(back);
        byte[]? next = local == null ? keyFile ?? back.Original : Profiles.Restore(local);
        byte[]? backup = keyFile == null ? null : saved != null && back.Owns(keyFile) ? saved :
            Apis.Seal(back with { ApiHash = SHA256.HashData(keyFile) });

        var interim = backup ?? saved ?? Apis.Seal(back);
        var destination = target == null ? requested ?? back.Accounts.SingleOrDefault(a => a.Current) : null;
        try
        {
            Stage(before, prior, saved, after, next, interim, destination);
            if (saved == null) Apis.Save(null, interim);
            if (prior != null) LocalFile.Replace(auth, prior, null);
            if (saved != null && backup != null && backup != saved) Apis.Save(saved, backup);
            config.Replace(before, after);
            if (target == null)
            {
                // Check the effective endpoint before the official login can be loaded.
                using var server = Service();
                server.Verify(null, requireFile: true);
            }
            if (config.Read() != after) throw new IOException("服务设置已变化，已停止恢复登录。");
            if (next != null) LocalFile.Replace(auth, null, next);
            if (target == null)
            {
                // Keep the return copy until Codex has confirmed the intended user and workspace.
                var expected = local ?? back.Accounts.SingleOrDefault(a => a.Current);
                if (!Demo && expected == null && requested != null)
                    throw new IOException("找不到对应的原官方登录，请刷新后重试。");
                if (expected != null && !Demo)
                {
                    try
                    {
                        using var check = Service();
                        check.Verify(null, requireFile: true, owner: expected);
                        if (requested is { Current: false, Stored: false }) check.Select(requested);
                    }
                    catch (Exception e) { throw new IOException("未确认目标官方账号和工作区，请检查网络后重试。若授权已失效，请在 Codex 中重新登录。", e); }
                }
                if (config.Read() != after) throw new IOException("服务设置已变化，请核对配置后重试。");
                Apis.Save(interim, null);
            }
            else
            {
                using var server = Service();
                server.Verify(target);
                if (!LocalFile.Equal(LocalFile.Read(auth), next) || config.Read() != after)
                    throw new IOException("登录或服务配置已更改。");
            }
        }
        finally { if (local != null && next != null) CryptographicOperations.ZeroMemory(next); }
        return back.Accounts.SingleOrDefault(a => a.Current);
    }

    public string Repair(Func<bool>? consent = null, string scope = "all", bool scan = false, bool portable = true, bool infer = false, bool trust = false, bool full = false)
    {
        using var gate = File.Open(Path.Combine(data, "switch.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        using var maintenance = scan ? null : Maintenance.Begin(appId == null ? data :
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (!scan && appId != null) CloseDesktop(false);
        var owner = Accounts().SingleOrDefault(a => a.Current);
        var note = scope is "history" or "all" ? Replay.Prepare(home, data, owner, consent, portable, scan, full) : "";
        if (scope != "history")
        {
            bool api = Active != null;
            note += PrepareProjects(owner, api, api ? null : DesktopState.Owner(owner), scan, scope, infer, trust);
        }
        return note == "" ? "未发现需要处理的记录。" : note.Trim();
    }

    string OpenDesktop(bool requireWindow = false)
    {
        if (appId == null) return "";
        try
        {
            using var launch = Process.Start("explorer.exe", @"shell:AppsFolder\" + appId);
            var exe = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(cli))!, "ChatGPT.exe");
            int session = Process.GetCurrentProcess().SessionId;
            for (int i = 0; i < 60; i++)
            {
                Thread.Sleep(250);
                foreach (var p in Process.GetProcessesByName("ChatGPT"))
                using (p)
                {
                    try
                    {
                        if (!p.HasExited && p.SessionId == session && p.MainWindowHandle != 0 &&
                            string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                            return "已检测到 Codex 窗口。";
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
        }
        catch (System.ComponentModel.Win32Exception) { }
        if (requireWindow) throw new IOException("未检测到 Codex 窗口。");
        return "未检测到窗口，请从开始菜单打开 Codex。";
    }

    void CloseDesktop(bool request = true)
    {
        string desktop = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(cli))!, "ChatGPT.exe");
        int session = Process.GetCurrentProcess().SessionId;
        bool Running(bool close)
        {
            bool found = false;
            foreach (var p in Process.GetProcessesByName("ChatGPT").Concat(Process.GetProcessesByName("codex")))
            using (p)
            {
                if (p.HasExited || p.SessionId != session) continue;
                if (p.ProcessName.Equals("codex", StringComparison.OrdinalIgnoreCase)) { found = true; continue; }
                if (!string.Equals(p.MainModule?.FileName, desktop, StringComparison.OrdinalIgnoreCase)) continue;
                found = true;
                if (!close || p.MainWindowHandle == 0) continue;
                var name = new System.Text.StringBuilder(512);
                int length = name.Capacity;
                if (GetApplicationUserModelId(p.Handle, ref length, name) != 0 || name.ToString() != appId ||
                    !p.CloseMainWindow()) throw new IOException("请先保存工作并正常退出 Codex。");
            }
            return found;
        }
        if (!Running(request)) return;
        if (!request) throw new IOException("单独修复前请先保存工作并退出 Codex 和命令行。");
        for (int i = 0; i < 35; i++)
        {
            Thread.Sleep(200);
            if (!Running(false)) return;
        }
        throw new IOException("Codex 或命令行仍在运行，未更改连接。请保存工作并退出后重试。");
    }

    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    static extern int GetApplicationUserModelId(IntPtr process, ref int length, System.Text.StringBuilder name);
}

// The independent QQ assistant needs time to reconnect after Codex starts again.
sealed class Maintenance : IDisposable
{
    readonly string path;
    readonly Timer renewal;
    public static Maintenance? Begin(string local)
    {
        string dir = Path.Combine(local, "CodexDesktopWeixin");
        return File.Exists(Path.Combine(dir, "settings.json")) ? new(Path.Combine(dir, "maintenance.json")) : null;
    }

    Maintenance(string marker)
    {
        path = marker;
        Write(180);
        renewal = new Timer(_ => Refresh(180), null, 60_000, 60_000);
    }

    void Write(int seconds)
    {
        var now = DateTimeOffset.UtcNow;
        LocalFile.Replace(path, LocalFile.Read(path), JsonSerializer.SerializeToUtf8Bytes(new {
            version = 1, reason = "codex_profile_switch", action = "graphical",
            created_at = now.ToString("O"), expires_at = now.AddSeconds(seconds).ToString("O") }));
    }

    void Refresh(int seconds)
    {
        try { Write(seconds); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Previous marker expires. */ }
    }

    public void Dispose()
    {
        renewal.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Refresh(90);
    }
}

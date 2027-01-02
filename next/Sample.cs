using Microsoft.Data.Sqlite;
using System.IO;

namespace Switcher;

static class Sample
{
    const string Prefs = "# 示例\r\nmodel_provider = 'openai' # 保留\r\n[analytics]\r\nenabled=false\r\n[feedback]\r\nenabled=false\r\n";
    const string Original = "00000000-0000-4000-8000-000000000001";
    static SqliteConnection Connect(string home, string file)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(home,file), Pooling = false }.ToString());
        db.Open();
        return db;
    }
    static void Execute(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public static int Run(string cli, bool check)
    {
        var work = Directory.CreateTempSubdirectory("codex-demo-");
        try
        {
            foreach (string name in Environment.GetEnvironmentVariables().Keys)
                if (new[] { "CODEX_", "CHATGPT_", "OPENAI_", "ANTHROPIC_" }.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    Environment.SetEnvironmentVariable(name, null);
            string home = work.CreateSubdirectory("home").FullName;
            string data = Directory.CreateDirectory(Path.Combine(home, "demo")).FullName;
            foreach (var key in new[] { "CODEX_HOME", "CODEX_SQLITE_HOME" }) Environment.SetEnvironmentVariable(key, home);
            foreach (var key in new[] { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "HOME", "TEMP", "TMP" })
                Environment.SetEnvironmentVariable(key, work.FullName);
            foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }) Environment.SetEnvironmentVariable(key, "http://127.0.0.1:1");
            Environment.SetEnvironmentVariable("NO_PROXY", "localhost,127.0.0.1");
            var app = new Switch(home, data, cli, null, true);
            Seed(home, app, cli);
            if (check)
            {
                Check(home, app);
                CheckImport(work.CreateSubdirectory("upgrade").FullName, cli);
            }
            else new System.Windows.Application().Run(new MainWindow(app));
            return 0;
        }
        finally
        {
            for (int attempt = 0; ; attempt++)
                try { work.Delete(true); break; }
                catch (IOException) when (attempt < 10) { Thread.Sleep(250); }
        }
    }

    static async Task ServeWorkspace(System.Net.Sockets.TcpListener listener)
    {
        const string workspace = """{"accounts":[{"id":"A","workspace_backend_origin":"https://chatgpt.com","account_routing_override":"NO_CONSTRAINT"}]}""";
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                using var input = new StreamReader(stream);
                while (await input.ReadLineAsync() is { Length: > 0 }) { }
                await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: {workspace.Length}\r\n\r\n{workspace}"));
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or System.Net.Sockets.SocketException) { }
    }

    static void CheckImport(string home, string cli)
    {
        var root = Directory.CreateDirectory(Path.Combine(home, "old")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(home, "new")).FullName;
        var vault = Directory.CreateDirectory(Path.Combine(root, "profiles")).FullName;
        Environment.SetEnvironmentVariable("CODEX_HOME", home);
        Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME", home);
        var app = new Switch(home, data, cli, null);
        byte[] Encode(string value) => System.Text.Encoding.UTF8.GetBytes(value);
        void Save(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(vault, name + ".auth.dpapi"),
            System.Security.Cryptography.ProtectedData.Protect(bytes, Encode("CodexProfileSwitcher/v1|" + home),
                System.Security.Cryptography.DataProtectionScope.CurrentUser));
        string url = "http://127.0.0.1:1/v1";
        string catalog = Path.Combine(root, "relay-models.json");
        var config = new Settings(home);
        using var mock = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        mock.Start();
        _ = ServeWorkspace(mock);
        string prefs = $"chatgpt_base_url = 'http://{mock.LocalEndpoint}/backend-api'\n" + Prefs;
        string old = $"openai_base_url = '{url}'\nmodel_catalog_json = '{catalog}'\n" + prefs;
        string auth = Path.Combine(home, "auth.json");
        var api = Encode("""{"OPENAI_API_KEY":"fixture"}""");
        Save("api", api);
        byte[] Fixture(string user)
        {
            var claims = Encode($$$"""{"email":"demo@example.invalid","https://api.openai.com/auth":{"chatgpt_user_id":"{{{user}}}","user_id":"{{{user}}}","chatgpt_account_id":"A","chatgpt_plan_type":"plus"}}""");
            var id = "test." + Convert.ToBase64String(claims).TrimEnd('=').Replace('+','-').Replace('/','_') + ".test";
            var login = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { auth_mode = "chatgpt",
                tokens = new { id_token = id, access_token = "sample", refresh_token = "fixture", account_id = "A" },
                last_refresh = DateTimeOffset.UtcNow });
            Save(user, login);
            return login;
        }
        var original = Fixture("local");
        var alternate = Fixture("other");
        var registry = new { version = 1, codex_home = home, active_api_profile_id = "api", active_official_profile_id = "local",
            api_profiles = new[] { new { id = "api", name = "旧连接", auth_file = "api.auth.dpapi", base_url = url } },
            official_profiles = new[] { "local", "other" }.Select(id => new { id, name = id, owner = DesktopState.Owner(id, "A"), auth_file = id + ".auth.dpapi" }) };
        File.WriteAllBytes(Path.Combine(root, "profiles.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(registry));
        File.WriteAllBytes(auth, api);
        config.Replace(null, old);
        File.Delete(Path.Combine(vault, "local.auth.dpapi"));
        if (app.Profiles.Import(root) is not { Skipped: 1 } || app.Profiles.Recognize(old).Back != null)
            throw new Exception("缺少选中档案时错误地识别了返回目标");
        Save("local", original);
        if (app.Profiles.Import(root) is not { Apis: 1, Official: 2, Skipped: 0 } || app.Profiles.Import(root) != null ||
            app.Apis.List().Single().Id != app.Active || app.Accounts().Single(a => a.Current).User != "local" ||
            config.Read() != old || !api.SequenceEqual(File.ReadAllBytes(auth)) || app.Apis.Away) throw new Exception("导入");
        Console.WriteLine("通过   旧档案缺失后可重试，重复导入不新增，原 API、工作区和返回备份未改动");
        string offline = old.Replace(mock.LocalEndpoint!.ToString()!, "127.0.0.1:1");
        config.Replace(old, offline);
        try { app.Use(null); throw new Exception("未核对官方身份"); }
        catch (IOException) when (config.Read() == offline && api.SequenceEqual(File.ReadAllBytes(auth)) && !app.Apis.Away) { }
        config.Replace(offline, old);
        app.Use(null, app.Accounts().Single(a => a.Current));
        if (config.Read() != prefs || !original.SequenceEqual(File.ReadAllBytes(auth))) throw new Exception("旧版直接返回");
        config.Replace(prefs, prefs + "# updated\n");
        app.Recover();
        if (app.Active == null || !api.SequenceEqual(File.ReadAllBytes(auth)) || !config.Read()!.EndsWith("# updated\n"))
            throw new Exception("退回旧 API");
        app.Use(null);
        config.Replace(prefs + "# updated\n", prefs);
        Console.WriteLine("通过   官方核验失败回到旧 API，事后退回保留偏好，仍可再次返回原官方");
        var otherApi = app.Apis.Add("Y", "http://127.0.0.1:1/y", "sample");
        app.Use(otherApi);
        var live = File.ReadAllBytes(auth);
        var saved = app.Apis.Saved!;
        string online = config.Read()!;
        string interrupted = online.Replace(mock.LocalEndpoint.ToString()!, "127.0.0.1:1");
        config.Replace(online, interrupted);
        try { app.Use(null); throw new Exception("未核对原生登录"); }
        catch (IOException) when (config.Read() == interrupted && live.SequenceEqual(File.ReadAllBytes(auth)) &&
            LocalFile.Equal(app.Apis.Saved, saved)) { }
        config.Replace(interrupted, online);
        app.Use(null);
        if (app.Apis.Away || config.Read() != prefs || !original.SequenceEqual(File.ReadAllBytes(auth))) throw new Exception("重试回切");
        Console.WriteLine("通过   原生官方核验失败保留 API 和返回备份，网络恢复后可重试");
        config.Replace(prefs, old);
        File.WriteAllBytes(auth, api);
        app.Use(otherApi);
        app.Use(null);
        if (!original.SequenceEqual(File.ReadAllBytes(auth)) || config.Read() != prefs) throw new Exception("返回");
        app.Use(null, app.Accounts().Single(a => a.User == "other"));
        if (!alternate.SequenceEqual(File.ReadAllBytes(auth))) throw new Exception("其他官方工作区");
        app.Recover();
        if (!original.SequenceEqual(File.ReadAllBytes(auth))) throw new Exception("退回前一官方账号");
        app.Use(null, app.Accounts().Single(a => a.User == "other"));
        app.Use(null, app.Accounts().Single(a => a.User == "local"));
        if (!original.SequenceEqual(File.ReadAllBytes(auth))) throw new Exception("恢复官方工作区");
        Console.WriteLine("通过   旧 API → 新 API → 原官方 → 第二个官方 → 原官方，保留偏好");
    }

    public static void Seed(string home, Switch app, string cli)
    {
        File.WriteAllText(Path.Combine(home, "config.toml"), Prefs);
        using (var initial = new Codex(cli, home)) initial.Verify(null);
        app.Apis.Add("演示 X", "http://127.0.0.1:1/v1", "sample");
        using var desk = Connect(home, ".codex-global-state.sqlite");
        Execute(desk, $$$$"""
            CREATE TABLE settings(scope,key,value);
            INSERT INTO settings VALUES
              ('global','local-projects','{"one":{"id":"one"},"two":{"id":"two","chatGptBacking":{"projectId":"g","userId":"local","accountId":"A"} } }'),
              ('global','thread-project-assignments','{"{{{{Original}}}}":{"projectId":"two","projectKind":"local"}}'),
              ('global','thread-project-membership-host-ids','{"{{{{Original}}}}":"local"}');
            """);
        using var state = Connect(home,"state_5.sqlite");
        Execute(state, $$$$"""
            INSERT INTO projects(id,name,position,created_at_ms,updated_at_ms,metadata)
              VALUES('p1','示例项目',1,1,1,'{"codex.localProjectId":"one"}'),
                ('p2','示例项目',2,2,2,json_object('codex.localProjectId','two','codex.chatGptBacking',
                    CAST(json_object('userId','local','accountId','A','projectId','g') AS TEXT) || ''));
            INSERT INTO threads(id,project_id,name,updated_at,created_at,archived,source,model_provider,
                rollout_path,cwd,title,sandbox_policy,approval_mode,has_user_event)
              VALUES('{{{{Original}}}}','p2','发布前的检查清单',1,1,0,'vscode','openai',
                 'demo.jsonl','.','Sample','{}','never',1);
            """);
        using var setup = desk.CreateCommand();
        setup.CommandText = """
            UPDATE settings SET value=json_set(value,'$.two.name','示例项目','$.two.rootPaths',json_array($home))
                WHERE key='local-projects';
            INSERT INTO settings VALUES('global','project-order','["one","two"]');
            """;
        setup.Parameters.AddWithValue("$home",home);
        setup.ExecuteNonQuery();
        using var root = state.CreateCommand();
        root.CommandText = "INSERT INTO project_roots(project_id,path,position) VALUES('p2',$home,0)";
        root.Parameters.AddWithValue("$home",home);
        root.ExecuteNonQuery();
    }

    public static void Check(string home, Switch app)
    {
        void Expect(bool ok, string step) { if (!ok) throw new Exception(step); Console.WriteLine("通过   " + step); }
        var account = app.Accounts().Single();
        bool Intact(bool linked)
        {
            using var state = Connect(home, "state_5.sqlite");
            using var desktop = Connect(home, ".codex-global-state.sqlite");
            using var record = state.CreateCommand();
            record.CommandText = """
                SELECT (SELECT count(*) FROM projects)=2 AND EXISTS(SELECT 1 FROM projects WHERE id='p1')
                    AND (metadata ->> '$."codex.chatGptBacking"' IS NOT NULL)=$linked
                    AND EXISTS(SELECT 1 FROM threads WHERE id=$thread AND project_id='p2')
                FROM projects WHERE id='p2'
                """;
            record.Parameters.AddWithValue("$thread", Original);
            record.Parameters.AddWithValue("$linked", linked);
            using var catalog = desktop.CreateCommand();
            catalog.CommandText = "SELECT (value ->> '$.two.chatGptBacking' IS NOT NULL)=$linked FROM settings WHERE key='local-projects'";
            catalog.Parameters.AddWithValue("$linked", linked);
            return record.ExecuteScalar() is 1L && catalog.ExecuteScalar() is 1L;
        }
        bool Pending(int count, bool infer = false) =>
            app.Repair(scope: "projects", scan: true, infer: infer).Contains($"待补齐项目归属 {count} 条");
        Expect(Intact(true), "同名项目和原聊天已就绪");
        using (var pending = Connect(home, ".codex-global-state.sqlite"))
        {
            Execute(pending, """INSERT INTO settings VALUES ('electron-owner-atoms:local','app-server-pending-project-deletions-by-host','{"local":{"two":{}}}')""");
            Expect(new Projects(home, Path.Combine(home, "demo")).Apply(true, account).Contains("已跳过") && Intact(true),
                "切换时跳过待删除项目");
            Execute(pending, "DELETE FROM settings WHERE scope='electron-owner-atoms:local'");
        }
        var api = app.Apis.List().Single();
        var settings = new Settings(home);
        Expect(Settings.Plan(Settings.Plan(null, api), null) == null, "原本没有配置时能恢复原状");
        using (File.Open(Path.Combine(home, "config.toml"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { app.Use(api); throw new Exception("未识别配置占用"); }
            catch (IOException) { Expect(settings.Read() == Prefs, "配置被占用时原样保留"); }
        }
        var auth = Path.Combine(home, "auth.json");
        var original = """{"auth_mode":"apikey","OPENAI_API_KEY":"fixture-only"}"""u8.ToArray();
        File.WriteAllBytes(auth, original);
        app.Use(api);
        Expect(app.Active == api.Id && Intact(false),
            "切到 API 后沿用原项目和原聊天，不创建副本");
        app.Use(null, account);
        Expect(Intact(true), "返回官方恢复云端关联，项目和聊天 ID 不变");
        app.Use(api);
        var second = app.Apis.Add("演示 Y", "http://127.0.0.1:1/y", "sample-y");
        var previous = File.ReadAllBytes(auth);
        app.Use(second);
        app.Use(second);
        settings.Replace(settings.Read(), settings.Read() + "# updated\r\n");
        app.Recover();
        Expect(app.Active == api.Id && previous.SequenceEqual(File.ReadAllBytes(auth)) &&
            settings.Read()!.EndsWith("# updated\r\n") && !app.CanReturn, "重新应用后仍能退回上个 API，保留新偏好");
        settings.Replace(settings.Read(), settings.Read()!.Replace("# updated\r\n", ""));
        app.Use(second);
        Expect(app.Description() == second.ToString() && app.Accounts().Single() == account,
            "更换 API 后识别新密钥和原账号");
        File.Delete(Path.Combine(home, "demo", second.Id + ".dpapi"));
        settings.Replace(settings.Read(), settings.Read() + "\r\n# 编辑后保留\r\n");
        File.Delete(Path.Combine(home, "demo", api.Id + ".dpapi"));
        Expect(!app.Apis.List().Any() && app.Description().Contains("变化"), "原 API 档案缺失时明确提示");
        using var desk = Connect(home,".codex-global-state.sqlite");
        using var index = Connect(home,"state_5.sqlite");
        Execute(index,"PRAGMA locking_mode=EXCLUSIVE; BEGIN EXCLUSIVE; UPDATE threads SET updated_at=2;");
        Execute(desk,"BEGIN EXCLUSIVE");
        app.Use(null, account);
        Execute(desk,"COMMIT");
        Execute(index,"ROLLBACK");
        index.Close();
        app.Repair(scope: "desktop");
        Expect(settings.Read() == Prefs + "\r\n# 编辑后保留\r\n" && original.SequenceEqual(File.ReadAllBytes(auth))
            && !app.Apis.Away, "双库占用时仍可恢复登录和偏好");
        Expect(Intact(true), "解锁后可恢复原项目关联");
        index.Open();
        using var local = index.CreateCommand();
        local.CommandText = "UPDATE threads SET project_id=NULL,cwd=$home";
        local.Parameters.AddWithValue("$home",home);
        local.ExecuteNonQuery();
        using var host = desk.CreateCommand();
        host.CommandText = $"UPDATE settings SET value=json_object('{Original}',$host) WHERE key='thread-project-membership-host-ids'";
        host.Parameters.AddWithValue("$host","local:" + home);
        host.ExecuteNonQuery();
        Expect(Pending(1), "仅桌面端记录归属时识别当前工作区");
        app.Use(app.Apis.Add("演示 Z", "http://127.0.0.1:1/z", "sample-z"));
        Execute(desk,"DELETE FROM settings WHERE key LIKE 'thread-project-%'");
        Expect(Intact(false), "切换时自动补齐原生项目归属");
        app.Use(null, account);
        Execute(index,"UPDATE threads SET project_id=NULL");
        local.CommandText = "DELETE FROM project_roots WHERE project_id='p2'; INSERT INTO project_roots(project_id,path,position) VALUES('p1',$home,0)";
        local.ExecuteNonQuery();
        Expect(Pending(0) && Pending(1, true) &&
            Directory.GetFiles(Path.Combine(home, "demo"), "projects-*.dpapi").Length == 1,
            "先备份原归属，仅在明确指定时按唯一目录推断");
        Execute(index,"UPDATE threads SET thread_source='automation'");
        Expect(Pending(0, true), "自动任务不混入聊天");
        Execute(index,"UPDATE threads SET thread_source=NULL");
        Execute(desk,$"""INSERT INTO settings VALUES ('global','projectless-thread-ids','["{Original}"]')""");
        Expect(Pending(0, true), "主动移出的聊天不重新归属");
        Execute(desk,"DELETE FROM settings WHERE key='projectless-thread-ids'");
        Execute(index, "UPDATE threads SET project_id='p2'");
        var data = Path.Combine(home, "demo");
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName, $"rollout-{Original}.jsonl");
        var history = $$$$"""
            {"type":"session_meta","payload":{"id":"{{{{Original}}}}","model_provider":"sample_api"}}
            {"type":"response_item","payload":{"type":"function_call","id":"remote","call_id":"remote"}}
            {"type":"event_msg","payload":{"item":{"id":"remote","text":"cqs-example"}}}
            {"type":"compacted","payload":{"replacement_history":[{"type":"message","id":"remote","content":[]},{"id":"remote","type":"compaction","encrypted_content":"cqs-example"}],"replacement_history_metadata":[{},{"history_sequence":12,"compaction_model_hash":"3000"}],"retained_context":{"assistant_messages":[{"phase":"final_answer","complete":true,"text":"原答复😀"}]}}}
            """;
        history += "\n" + history.Split('\n')[^1].Replace("cqs-example", "opaque-example");
        File.WriteAllText(path, history);
        using var set = index.CreateCommand();
        set.CommandText = "UPDATE threads SET rollout_path=$path,model_provider='sample_api'";
        set.Parameters.AddWithValue("$path", path);
        set.ExecuteNonQuery();
        Replay.Prepare(home, data, account, null);
        Expect(File.ReadAllText(path) == history, "未确认摘要转换时保留原聊天");
        Replay.Prepare(home, data, account, () => true);
        var lines = File.ReadAllLines(path);
        var old = history.Split('\n');
        int Size(string line) => System.Text.Encoding.UTF8.GetByteCount(line.TrimEnd('\r'));
        Expect(lines.Select(Size).SequenceEqual(old.Select(Size)) && lines[0].Contains("\"openai\"") &&
            lines[1].Contains("\"id\":null,\"call_id\":\"remote\"") && lines[2] == old[2].TrimEnd('\r') &&
            lines[3].Contains("\"id\":null") && lines[3].Contains("\"output_text\",\"text\":\"原答复😀\"") &&
            !lines[3].Contains("cqs-example") && lines[4].TrimEnd() == lines[3].TrimEnd() &&
            Intact(true) && Replay.Prepare(home, data, account, () => true) == "",
            "两种摘要均可替换，原 ID、界面、工具关联与分页位置保留，重复处理无变化");
        var extra = """
            {"type":"response_item","payload":{"type":"reasoning","id":"r","summary":[],"encrypted_content":"opaque"}}
            {"type":"response_item","payload":{"type":"message","id":7,"role":"assistant","content":[{"type":"input_text","text":"原文"}],"encrypted_content":"opaque"}}
            {"type":"response_item","payload":{"id":"z","type":"function_call","call_id":"z","arguments":"{}"}}
            {"type":"response_item","payload":{"type":"function_call_output","call_id":"z","output":"ok","id":"a"}}
            """;
        File.AppendAllText(path, "\n" + extra);
        var before = File.ReadAllBytes(path);
        Expect(app.Repair(scope: "history", scan: true).Contains("2 条加密") &&
            app.Repair(() => false, "history").Contains("未完成") && File.ReadAllBytes(path).SequenceEqual(before),
            "检查或拒绝转换不会改动原记录");
        var outcome = app.Repair(() => true, "history");
        var tail = File.ReadAllLines(path).TakeLast(4).ToArray();
        Expect(outcome.Contains("2 条服务") && tail[0].Contains("\"other\"") && tail[1].Contains("原文") && tail[1].Contains("output_text") &&
            tail.All(l => !l.Contains("opaque") && !l.Contains("\"id\"")) && tail.Skip(2).All(l => l.Contains("\"call_id\":\"z\"")) &&
            tail.Select(Size).SequenceEqual(extra.Split('\n').Select(Size)) && Replay.Prepare(home, data, account, () => true) == "",
            "独立修复清理推理与消息附加内容，纠正文本格式，兼容短 ID 和数字 ID，保留工具配对");
        File.AppendAllText(path, "\n" + """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"input_text","text":"原文😀"}]}}""");
        Expect(app.Repair(scope: "history").Contains("已纠正 1 条") && File.ReadLines(path).Last().Contains("\"output_text\",\"text\":\"原文😀\""),
            "无分页索引的旧答复缺少 ID 时仍可纠正文本类型");
        Execute(index,"DELETE FROM threads");
        index.Close();
        Expect(Pending(0, true), "已删除对话没有重新出现");
    }
}

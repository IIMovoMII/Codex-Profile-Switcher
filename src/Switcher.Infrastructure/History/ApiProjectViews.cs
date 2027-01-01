using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Switcher.Core.Abstractions;
using Switcher.Core.Paths;
using Switcher.Core.Profiles;
using Switcher.Core.Switching;
using Switcher.Infrastructure.Profiles;

namespace Switcher.Infrastructure.History;

// Only the local presentation and local membership change. The original
// project and all ChatGPT metadata stay on the original records.
public sealed class ApiProjectViews(SwitcherPaths paths, ISwitcherFileSystem files, ISecretProtector protector) : IApiProjectViews
{
    private const string Projects = "local-projects";
    private const string Assignments = "thread-project-assignments";
    private const string Hosts = "thread-project-membership-host-ids";
    private const string Order = "project-order";
    private const string Projectless = "projectless-thread-ids";
    private const string Mapping = "app-server-project-id-by-legacy-project-id-by-host";
    private const string Sidebar = "unified-sidebar-project-order-v1";
    private const string ApiScope = "electron-owner-atoms:signed-out";
    private string Global => paths.DesktopStateDatabase;
    private string State => paths.ProjectStateDatabase;
    private string Control => paths.ProjectViewsFile;
    private string Host => "local:" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.CodexHome));

    private sealed record View(string Name, string Root, string Owner, string Backend, string Binding,
        string? Alias, Dictionary<string, string?> Previous, bool Active = false, bool Disabled = false);
    private sealed record Registry(int Version, string Home, Dictionary<string, View> Views);
    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));
    private static string Fingerprint(string[] values) => Hash(JsonSerializer.SerializeToUtf8Bytes(values));
    private static InvalidDataException Conflict() => new("本地项目、目录或归属已变化，未覆盖。请检查项目及本地备份。");
    private Registry ReadRegistry(byte[]? encrypted)
    {
        if (encrypted is null) return new(1, Host, new());
        var bytes = protector.Unprotect(encrypted);
        try
        {
            var registry = JsonSerializer.Deserialize<Registry>(bytes);
            if (registry?.Version != 1 || registry.Home != Host || registry.Views is null) throw Conflict();
            return registry;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public IReadOnlyList<LocalChatLink> Chats(string? owner) => LinkedProjectChats.Read(paths, owner);

    public IReadOnlyList<ProjectViewChoice> Choices(string? owner)
    {
        if (string.IsNullOrWhiteSpace(owner)) return [];
        var views = ReadRegistry(files.FileExists(Control) ? files.ReadAllBytes(Control) : null).Views;
        var result = views.Where(x => x.Value.Owner == owner && !x.Value.Disabled)
            .Select(x => new ProjectViewChoice(x.Key, x.Value.Name, true, x.Value.Root)).ToList();
        if (!files.FileExists(Global) || !files.FileExists(State)) return result;
        using var db = Open(Global, true);
        foreach (var (id, value) in ReadOptional(db, Projects)?.AsObject() ?? new JsonObject())
            if ((!views.TryGetValue(id, out var view) || (view.Disabled && view.Owner == owner)) &&
                value is JsonObject p && MatchesOwner(p, owner) && p["name"]?.GetValue<string>() is string name &&
                p["rootPaths"] is JsonArray { Count: 1 } roots && roots[0]?.GetValue<string>() is string root &&
                Path.IsPathFullyQualified(root) && Directory.Exists(root))
                result.Add(new(id, name, false, root));
        return result;
    }

    internal static bool MatchesOwner(JsonObject p, string? owner)
    {
        if (p["retiredChatGptBacking"] != null || p["chatGptBackingRecoveryPending"] != null ||
            p["chatGptBacking"] is not JsonObject binding ||
            binding["userId"]?.GetValue<string>() is not string user || string.IsNullOrWhiteSpace(user) ||
            binding["accountId"]?.GetValue<string>() is not string account || string.IsNullOrWhiteSpace(account) ||
            string.IsNullOrWhiteSpace(binding["projectId"]?.GetValue<string>())) return false;
        if (p["chatGptBackingCreation"] is { } creation &&
            (creation["userId"]?.ToString() != user || creation["accountId"]?.ToString() != account)) return false;
        return owner == CodexAuthAdapter.DesktopOwner(user, account);
    }

    internal static bool IsLocalHost(string? host, string home) => host == "local" ||
        string.Equals(host, "local:" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)), StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<FileMutation> Plan(ProfileKind target, string? owner, ProjectViewChoice? change = null)
    {
        var original = files.FileExists(Control) ? files.ReadAllBytes(Control) : null;
        if (original is null && change is null) return [];
        var registry = ReadRegistry(original);
        var views = registry.Views;
        if (change is not null)
        {
            views.TryGetValue(change.Id, out var selected);
            if (change.Enabled != (selected is { Disabled: false }) ||
                selected != null && (selected.Owner != owner || selected.Root != change.Root)) throw Conflict();
        }
        if (change is null && views.Values.All(v => v.Disabled || v.Active == (target == ProfileKind.Api && v.Owner == owner))) return [];
        var mutations = new List<FileMutation>();
        var sources = new[] { Global, State };
        var originals = sources.Select(ReadClosedDatabase).ToArray();
        var directory = Directory.CreateTempSubdirectory("switcher-view-");
        try
        {
            var copies = sources.Select(path => Path.Combine(directory.FullName, Path.GetFileName(path))).ToArray();
            for (var i = 0; i < copies.Length; i++) File.WriteAllBytes(copies[i], originals[i]);
            bool changed;
            using (var global = Open(copies[0], false))
            using (var state = Open(copies[1], false))
            {
                changed = Update(global, state, views, target, owner, change);
                if (changed)
                {
                    foreach (var db in new[] { global, state })
                    {
                        if (Scalar(db, "PRAGMA quick_check") != "ok") throw Conflict();
                        using var checkpoint = Command(db, "PRAGMA wal_checkpoint(TRUNCATE)");
                        if (Convert.ToInt32(checkpoint.ExecuteScalar()) != 0) throw Conflict();
                    }
                }
            }
            if (changed)
            {
                for (var i = 0; i < copies.Length; i++)
                {
                    var updated = ReadClosedDatabase(copies[i]);
                    if (!updated.AsSpan().SequenceEqual(originals[i]))
                        mutations.Add(new(sources[i], Hash(originals[i]), updated, "更新本地项目入口", true));
                }
                var backup = Path.Combine(paths.ProjectViewBackupsDirectory, DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "-" + Guid.NewGuid().ToString("N"));
                files.CreateDirectory(backup);
                for (var i = 0; i < sources.Length; i++)
                    files.WriteAtomic(Path.Combine(backup, Path.GetFileName(sources[i]) + ".dpapi"), protector.Protect(originals[i]));
                if (original is not null) files.WriteAtomic(Path.Combine(backup, Path.GetFileName(Control)), original);
                files.WriteAtomic(Path.Combine(backup, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(new
                {
                    version = 1, category = "api-project-views", codex_home = paths.CodexHome, status = "complete"
                }));
            }
            if (change is not null || changed)
                mutations.Add(new(Control, original is null ? null : Hash(original),
                    views.Count == 0 ? null : protector.Protect(JsonSerializer.SerializeToUtf8Bytes(registry)),
                    "记录 API 本地项目入口", original is not null));
            return mutations;
        }
        finally { directory.Delete(true); }
    }

    private byte[] ReadClosedDatabase(string path)
    {
        EnsureClosed(path);
        var size = new FileInfo(path).Length;
        if (size <= 0 || size > 64 * 1024 * 1024) throw new IOException("项目数据库大小超出本地入口支持范围，未修改。");
        return files.ReadAllBytes(path);
    }

    public static void EnsureClosed(string path)
    {
        if (File.Exists(path + "-journal") ||
            (File.Exists(path + "-wal") && new FileInfo(path + "-wal").Length != 0))
            throw new IOException("项目数据库仍在使用或有未合并的写入。请正常退出 Codex 后重试。");
        using var check = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        if (File.Exists(path + "-shm"))
            using (File.Open(path + "-shm", FileMode.Open, FileAccess.Read, FileShare.None)) { }
    }

    private bool Update(SqliteConnection global, SqliteConnection state, Dictionary<string, View> views,
        ProfileKind target, string? owner, ProjectViewChoice? change)
    {
        var projects = ReadObject(global, Projects);
        var assignments = ReadOptional(global, Assignments)?.AsObject() ?? new JsonObject();
        var hosts = ReadOptional(global, Hosts)?.AsObject() ?? new JsonObject();
        var order = Read(global, Order).AsArray();
        var mappings = ReadOptional(global, Mapping)?.AsObject();
        var mapping = mappings?[Host]?.AsObject() ?? new JsonObject();
        var excluded = (ReadOptional(global, Projectless)?.AsArray() ?? new JsonArray()).Select(x => x?.GetValue<string>()).ToHashSet();
        var sidebar = ReadOptional(global, Sidebar, ApiScope)?.AsArray();
        var pending = new HashSet<string>();
        using (var q = Command(global, "SELECT value FROM settings WHERE scope='global' AND key LIKE 'electron-owner-value:app-server-pending-project-deletions-by-host:%'"))
        using (var r = q.ExecuteReader())
            while (r.Read())
                if (JsonNode.Parse(r.GetString(0))?[Host] is JsonObject entries)
                    pending.UnionWith(entries.Select(x => x.Key));

        View Inspect(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.StartsWith("g-p-", StringComparison.Ordinal) ||
                pending.Contains(id) || !order.Any(x => x?.ToString() == id) ||
                projects[id] is not JsonObject p || p["id"]?.ToString() != id ||
                p["chatGptBacking"] is not JsonObject binding || p["retiredChatGptBacking"] != null ||
                p["chatGptBackingRecoveryPending"] != null || p["rootPaths"] is not JsonArray { Count: 1 } roots ||
                roots[0]?.GetValue<string>() is not string root || !Path.IsPathFullyQualified(root) ||
                p["name"]?.GetValue<string>() is not string name ||
                binding["userId"]?.GetValue<string>() is not string user || binding["accountId"]?.GetValue<string>() is not string account ||
                binding["projectId"]?.GetValue<string>() is not string cloud || string.IsNullOrWhiteSpace(cloud)) throw Conflict();
            var backend = mapping[id]?.GetValue<string>() ?? id;
            var projectOwner = CodexAuthAdapter.DesktopOwner(user, account);
            var metadata = JsonNode.Parse(Scalar(state, "SELECT metadata FROM projects WHERE id=$a", backend) ?? throw Conflict());
            if (pending.Contains(backend) || !MatchesOwner(p, projectOwner) || metadata?["codex.localProjectId"]?.ToString() != id ||
                metadata["codex.retiredChatGptBacking"] != null ||
                !JsonNode.DeepEquals(binding, JsonNode.Parse(metadata["codex.chatGptBacking"]?.GetValue<string>() ?? throw Conflict())) ||
                Scalar(state, "SELECT CASE WHEN count(*)=1 THEN min(path) END FROM project_roots WHERE project_id=$a", backend) != root) throw Conflict();
            return new(name, root, projectOwner, backend, Fingerprint([cloud]), null, new());
        }

        if (change is { Enabled: false })
        {
            var v = Inspect(change.Id);
            if (owner != v.Owner || v.Name != change.Name || v.Root != change.Root || !Directory.Exists(v.Root))
                throw new InvalidOperationException("请先在关联的官方账号下启用，或确认上次使用的官方账号与项目一致。");
            if (views.TryGetValue(change.Id, out var saved))
            {
                if (v.Backend != saved.Backend || v.Binding != saved.Binding) throw Conflict();
                if (saved.Alias != null && projects.ContainsKey(saved.Alias)) v = v with { Alias = saved.Alias };
            }
            views[change.Id] = v;
        }

        var changed = false;
        foreach (var (id, view) in views.ToArray())
        {
            if (view.Disabled || (change != null && change.Id != id)) continue;
            var enable = target == ProfileKind.Api && owner == view.Owner && !(change?.Id == id && change.Enabled);
            if (enable == view.Active) continue;
            // A removed entry must never be recreated from an old snapshot.
            if (view.Alias != null && (!projects.ContainsKey(view.Alias) || pending.Contains(view.Alias)))
            {
                if (change?.Id == id && change.Enabled) continue;
                throw new InvalidOperationException("API 入口已从桌面端移除。请在关联项目对话中关闭该入口，再继续切换。");
            }
            var actual = Inspect(id);
            if (actual.Root != view.Root || actual.Backend != view.Backend || actual.Owner != view.Owner || actual.Binding != view.Binding)
                throw Conflict();
            var alias = view.Alias ?? Guid.CreateVersion7().ToString();
            var marker = "codex:project:" + alias;
            var previous = view.Previous;
            if (enable && view.Alias == null)
            {
                if (!Directory.Exists(view.Root) || projects.ContainsKey(alias) || previous.Count > 0 ||
                    projects.Any(pair => pair.Key != id && pair.Value?["rootPaths"] is JsonArray paths &&
                        paths.Any(r => string.Equals(r?.ToString(), view.Root, StringComparison.OrdinalIgnoreCase)))) throw Conflict();
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                projects[alias] = new JsonObject { ["id"] = alias, ["name"] = actual.Name,
                    ["rootPaths"] = new JsonArray(view.Root), ["createdAt"] = now, ["updatedAt"] = now };
                order.Insert(0, alias);
                sidebar?.Insert(0, marker);
                Execute(state, """
                    INSERT INTO projects(id,name,metadata,position,created_at_ms,updated_at_ms)
                    VALUES ($a,$b,'{}',(SELECT coalesce(max(position),-1)+1 FROM projects),$c,$c)
                    """, alias, actual.Name, now);
                Execute(state, "INSERT INTO project_roots(project_id,position,path) VALUES($a,0,$b)", alias, view.Root);
            }
            else
            {
                if (projects[alias] is not JsonObject local || local["id"]?.ToString() != alias ||
                    local["chatGptBacking"] != null || local["chatGptBackingCreation"] != null ||
                    local["retiredChatGptBacking"] != null || local["chatGptBackingRecoveryPending"] != null ||
                    !JsonNode.DeepEquals(local["rootPaths"], projects[id]?["rootPaths"]) ||
                    mapping.ContainsKey(alias) || mapping.Any(x => x.Value?.ToString() == alias) ||
                    Scalar(state, "SELECT CASE WHEN count(*)=1 THEN min(path) END FROM project_roots WHERE project_id=$a", alias) != view.Root ||
                    JsonNode.Parse(Scalar(state, "SELECT metadata FROM projects WHERE id=$a", alias) ?? throw Conflict()) is not JsonObject localMetadata ||
                    localMetadata.Any(x => !x.Key.StartsWith("appearance.", StringComparison.Ordinal))) throw Conflict();
            }

            if (enable)
            {
                if (!Directory.Exists(view.Root) || previous.Count > 0) throw Conflict();
                views[id] = view with { Alias = alias, Name = actual.Name, Active = true };
            }
            var from = enable ? id : alias;
            var to = enable ? alias : id;
            foreach (var (thread, entry) in assignments)
            {
                if (entry is not JsonObject link || link["projectId"]?.ToString() != from ||
                    link["projectKind"]?.ToString() != "local" || link["projectOrigin"] != null ||
                    !IsLocalHost(hosts[thread]?.ToString(), paths.CodexHome) || excluded.Contains(thread) ||
                    !Guid.TryParseExact(thread, "D", out _) || (!enable && !previous.ContainsKey(thread))) continue;
                var current = Scalar(state, """
                    SELECT coalesce(project_id,'') FROM threads WHERE id=$a AND source='vscode'
                    AND thread_source='user' AND (archived=0 OR $b=1)
                    """, thread, enable ? 0 : 1);
                if (current is null) continue;
                if (enable && current.Length > 0 && current != view.Backend) throw Conflict();
                if (!enable && current != alias) continue;
                if (enable) previous.Add(thread, current.Length == 0 ? null : current);
                link["projectId"] = to;
                Execute(state, "UPDATE threads SET project_id=$b WHERE id=$a", thread, enable ? alias : previous[thread]);
            }

            if (!enable)
            {
                // New chats, moved chats and any edits keep their own local project.
                var keep = assignments.Any(x => x.Value?["projectId"]?.ToString() == alias) ||
                    Scalar(state, "SELECT id FROM threads WHERE project_id=$a LIMIT 1", alias) != null ||
                    ReadOptional(global,"project-appearances")?[alias] != null ||
                    Scalar(state,"SELECT metadata FROM projects WHERE id=$a", alias) != "{}" ||
                    projects[alias]?["name"]?.ToString() != view.Name ||
                    Scalar(state,"SELECT name FROM projects WHERE id=$a", alias) != view.Name;
                if (!keep)
                {
                    Execute(state, "DELETE FROM project_roots WHERE project_id=$a", alias);
                    Execute(state, "DELETE FROM projects WHERE id=$a", alias);
                    projects.Remove(alias);
                    Remove(order, alias);
                    if (sidebar != null) Remove(sidebar, marker);
                }
                else if (projects[alias]?["name"]?.ToString() == view.Name &&
                    Scalar(state,"SELECT name FROM projects WHERE id=$a", alias) == view.Name)
                {
                    var label = view.Name + " (API 本地)";
                    projects[alias]!["name"] = label;
                    Execute(state,"UPDATE projects SET name=$b WHERE id=$a",alias,label);
                }
                views[id] = keep ? actual with { Alias = alias } : actual;
            }
            changed = true;
        }
        if (change is { Enabled: true })
        {
            var saved = views[change.Id];
            if (!saved.Active && saved.Alias != null && projects.ContainsKey(saved.Alias))
                views[change.Id] = saved with { Disabled = true };
            else views.Remove(change.Id);
        }
        if (!changed) return false;
        Write(global, Projects, projects);
        if (assignments.Count > 0) Write(global, Assignments, assignments);
        Write(global, Order, order);
        if (sidebar != null) Write(global, Sidebar, sidebar, ApiScope);
        return true;
    }

    private static void Remove(JsonArray array, string value)
    {
        for (int i = array.Count - 1; i >= 0; i--)
            if (array[i]?.ToString() == value) array.RemoveAt(i);
    }

    private static SqliteConnection Open(string path, bool readOnly)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            ForeignKeys = true, Pooling = false, DefaultTimeout = 2
        }.ConnectionString);
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params object?[] args)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < args.Length; i++)
            command.Parameters.AddWithValue("$" + (char)('a' + i), args[i] ?? DBNull.Value);
        return command;
    }

    private static string? Scalar(SqliteConnection db, string sql, params object?[] args)
    {
        using var command = Command(db, sql, args);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : (string)value;
    }

    private static void Execute(SqliteConnection db, string sql, params object?[] args)
    {
        using var cmd = Command(db, sql, args);
        if (cmd.ExecuteNonQuery() != 1) throw Conflict();
    }

    private static JsonNode? ReadOptional(SqliteConnection db, string key, string scope = "global") =>
        Scalar(db, "SELECT value FROM settings WHERE scope=$a AND key=$b", scope, key) is string s ? JsonNode.Parse(s) : null;
    private static JsonNode Read(SqliteConnection db, string key) => ReadOptional(db, key) ?? throw Conflict();
    private static JsonObject ReadObject(SqliteConnection db, string key) => Read(db, key).AsObject();
    private static void Write(SqliteConnection db, string key, JsonNode value, string scope = "global") =>
        Execute(db, "UPDATE settings SET value=$c WHERE scope=$a AND key=$b", scope, key, value.ToJsonString());
}

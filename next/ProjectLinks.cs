using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Switcher;

// Both native project IDs stay in place. Only the account-specific fields
// need to be parked while the desktop uses a local API connection.
sealed partial class Projects(string home, string data)
{
    const string Catalog = "local-projects";
    const string Mapping = "app-server-project-id-by-legacy-project-id-by-host";
    const string Sidebar = "unified-sidebar-project-order-v1";
    const string ApiScope = "electron-owner-atoms:signed-out";
    string Global => Path.Combine(home, ".codex-global-state.sqlite");
    string State => Path.Combine(Index(home), "state_5.sqlite");
    string Control => Path.Combine(data, "project-links.dpapi");
    string Host => "local:" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
    byte[] Binding => System.Text.Encoding.UTF8.GetBytes("project-links\n" + Host.ToUpperInvariant());
    sealed record Link(string Backend, JsonArray Roots, JsonObject Desktop, JsonObject Native);
    static InvalidDataException Conflict() => new("项目关联记录不一致，已保留现场。");

    static JsonObject Fields(JsonObject source, string prefix = "")
    {
        var result = new JsonObject();
        foreach (var key in new[] { prefix + "chatGptBacking", prefix + "chatGptBackingCreation" })
            if (source[key] is { } value) result[key] = value.DeepClone();
        return result;
    }

    static void SetFields(JsonObject target, JsonObject fields, bool restore)
    {
        foreach (var (key, value) in fields)
            if (restore) target[key] = value!.DeepClone();
            else target.Remove(key);
    }

    static JsonNode? Decode(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var s)
        ? JsonNode.Parse(s) : value;

    static bool SameOrAbsent(JsonObject current, JsonObject saved) =>
        current.Count == 0 || JsonNode.DeepEquals(current, saved);

    byte[] Seal(object value) => ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value),
        Binding, DataProtectionScope.CurrentUser);

    public string Apply(bool api, Account? account, bool scan = false, string scope = "all", bool infer = false, bool trust = false)
    {
        var owner = DesktopState.Owner(account);
        var original = LocalFile.Read(Control);
        bool legacy = !File.Exists(Global);
        if (!File.Exists(State) || legacy && !File.Exists(Path.Combine(home, ".codex-global-state.json")))
            return original == null ? "" : " 项目库暂不可用，已保留关联备份。";
        var parked = original == null ? new Dictionary<string, Link>() :
            JsonSerializer.Deserialize<Dictionary<string, Link>>(
                ProtectedData.Unprotect(original, Binding, DataProtectionScope.CurrentUser)) ?? throw Conflict();

        using var db = Open(State, scan);
        if (!legacy) { using var attach = Command(db, "ATTACH DATABASE $a AS desktop", Global); attach.ExecuteNonQuery(); }
        using var begin = Command(db, scan ? "BEGIN" : "BEGIN IMMEDIATE");
        begin.ExecuteNonQuery();
        var old = legacy ? JsonNode.Parse(DesktopState.Catalog(home, owner))?.AsObject() : null;
        JsonNode? Setting(string key) => legacy ? old?[key] : ReadOptional(db, key);
        if (Setting(Catalog) is not JsonObject projects)
            return parked.Count == 0 ? "" : " 找不到原项目，已保留关联备份。";
        var order = Setting("project-order")?.AsArray();
        var mapping = Setting(Mapping)?.AsObject().FirstOrDefault(p =>
            string.Equals(p.Key, Host, StringComparison.OrdinalIgnoreCase)).Value?.AsObject();
        bool editLinks = scope != "projects" && !legacy;
        var sidebar = editLinks ? ReadOptional(db, Sidebar, ApiScope)?.AsArray() : null;
        HashSet<string> pending = legacy ? [] : PendingProjects(db);
        var eligible = new Dictionary<string, string>();
        var updates = new List<(string Id, string Before, string After)>();
        var restored = new List<string>();
        var previous = projects.DeepClone();
        var oldSidebar = sidebar?.DeepClone();
        int skipped = 0, count = 0;
        foreach (var (id, node) in projects)
        {
            if (node is not JsonObject project) continue;
            parked.TryGetValue(id, out var link);
            var desktop = Fields(project);
            bool linked = link != null || desktop.Count > 0;
            bool mine = linked && MatchesOwner(link?.Desktop ?? desktop, owner);
            if (linked && !mine && link == null) continue;
            var mapped = mapping?[id]?.ToString();
            if ((project["id"]?.ToString() ?? id) != id || project["retiredChatGptBacking"] != null ||
                project["chatGptBackingRecoveryPending"] != null || pending.Contains(id))
            { skipped++; continue; }
            // Older local projects only have a host mapping. Cloud-linked projects
            // also require an explicit, unique local ID in the native index.
            var backend = Scalar(db, """
                SELECT CASE WHEN count(*)=1 THEN min(id) END FROM projects
                WHERE metadata ->> '$."codex.localProjectId"'=$a
                   OR (metadata ->> '$."codex.localProjectId"' IS NULL AND id=$b)
                """, id, linked ? null : mapped ?? id);
            if (string.IsNullOrWhiteSpace(backend) || pending.Contains(backend) || mapped != null && mapped != backend ||
                Scalar(db, "SELECT coalesce(metadata,'{}') FROM projects WHERE id=$a", backend) is not string raw ||
                JsonNode.Parse(raw) is not JsonObject metadata || metadata["codex.retiredChatGptBacking"] != null ||
                metadata["codex.chatGptBackingRecoveryPending"] != null)
            { skipped++; continue; }
            var native = Fields(metadata, "codex.");
            if (!linked)
            {
                if (native.Count == 0) eligible[id] = backend;
                else skipped++;
                continue;
            }

            var binding = (link?.Desktop ?? desktop)["chatGptBacking"]!;
            bool local = api && mine;
            if (project["id"]?.ToString() != id || pending.Contains(binding["projectId"]!.ToString()) ||
                order != null && !order.Any(x => x?.ToString() == id) ||
                project["rootPaths"] is not JsonArray { Count: > 0 } roots ||
                roots.Any(r => r?.ToString() is not { } path || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
                    local && !Directory.Exists(path)) ||
                !JsonNode.DeepEquals(roots, JsonNode.Parse(Scalar(db, """
                    SELECT json_group_array(path ORDER BY position) FROM project_roots WHERE project_id=$a
                    """, backend)!)))
            { skipped++; continue; }
            if (link == null)
            {
                if (!JsonNode.DeepEquals(binding, Decode(native["codex.chatGptBacking"])) ||
                    !JsonNode.DeepEquals(desktop["chatGptBackingCreation"], Decode(native["codex.chatGptBackingCreation"])))
                { skipped++; continue; }
                link = new(backend, roots.DeepClone().AsArray(), desktop, native);
            }
            else if (link.Backend != backend || !JsonNode.DeepEquals(link.Roots, roots) ||
                !SameOrAbsent(desktop, link.Desktop) || !SameOrAbsent(native, link.Native))
            { skipped++; continue; }

            if (mine) eligible[id] = backend;
            if (!editLinks || !local && !parked.ContainsKey(id)) continue;
            if (local) parked[id] = link;
            // A retry also handles a crash before or after either database commit.
            if (!local) restored.Add(id);
            bool changeDesktop = (desktop.Count > 0) == local;
            bool changeNative = (native.Count > 0) == local;
            var marker = "codex:project:" + id;
            bool show = local && sidebar != null && !sidebar.Any(x => x?.ToString() == marker);
            if (!changeDesktop && !changeNative && !show) continue;
            if (show) sidebar!.Add(marker);
            if (changeDesktop) SetFields(project, link.Desktop, !local);
            if (changeNative)
            {
                SetFields(metadata, link.Native, !local);
                updates.Add((backend, raw, metadata.ToJsonString()));
            }
            count++;
        }
        skipped += parked.Keys.Count(id => !projects.ContainsKey(id));
        string note = skipped == 0 ? "" : $" {skipped} 个项目待删除、目录缺失或关联不一致，已跳过。";
        var changes = scope == "desktop" ? [] : Assignments(db, account, eligible,
            Setting("thread-project-assignments") as JsonObject, Setting("thread-project-membership-host-ids") as JsonObject,
            Setting("projectless-thread-ids") as JsonArray, legacy, infer, trust);
        if (scan)
        {
            if (scope != "projects") note += $" 待整理 {count} 个项目。";
            if (scope != "desktop") note += $" 待补齐项目归属 {changes.Count(a => a.Previous == null)} 条。";
            if (trust) note += $" 待改归属 {changes.Count(a => a.Previous != null && a.Project != null)} 条，待移出 {changes.Count(a => a.Project == null)} 条。";
            return note;
        }
        if (changes.Count > 0)
        {
            LocalFile.Replace(Path.Combine(data, $"projects-{DateTime.UtcNow.Ticks}.dpapi"), null, Seal(changes));
            foreach (var (thread, before, after) in changes)
            {
                Execute(db, "UPDATE threads SET project_id=$b WHERE id=$a AND project_id IS $c AND archived=0", thread, after, before);
                if (Scalar(db, "SELECT id FROM threads WHERE id=$a AND project_id IS $b", thread, after) != thread) throw Conflict();
            }
            note += $" 已{(trust ? "校正" : "补齐")} {changes.Count} 条聊天的项目归属。";
        }
        if (count > 0)
        {
            // Persist just the original link fields before either database can change.
            // Restore from the current project, never replace assignments or the entire snapshot.
            var backup = Path.Combine(data, $"project-links-backup-{DateTime.UtcNow.Ticks}.dpapi");
            LocalFile.Replace(backup, null, Seal(new { parked, oldSidebar, updates = updates.Select(x => new { x.Id, x.Before }) }));
            if (api)
            {
                var next = Seal(parked);
                LocalFile.Replace(Control, original, next);
                original = next;
            }
            foreach (var (id, before, after) in updates)
            {
                Execute(db, "UPDATE projects SET metadata=$b WHERE id=$a AND metadata=$c", id, after, before);
                if (Scalar(db,"SELECT metadata FROM projects WHERE id=$a",id) != after) throw Conflict();
            }
            if (!JsonNode.DeepEquals(previous, projects)) Write(db, Catalog, projects);
            if (sidebar != null && !JsonNode.DeepEquals(oldSidebar, sidebar)) Write(db, Sidebar, sidebar, ApiScope);
        }
        using var commit = Command(db, "COMMIT");
        commit.ExecuteNonQuery();
        if (restored.Count > 0)
        {
            foreach (var id in restored) parked.Remove(id);
            LocalFile.Replace(Control, original, parked.Count == 0 ? null : Seal(parked));
        }
        return (count == 0 ? "" : $" 已整理 {count} 个原项目。") + note;
    }

    // Desktop versions store pending deletions in different scopes, keyed by
    // local, backend or cloud ID. Use the same signals as the project list.
    static HashSet<string> PendingProjects(SqliteConnection db)
    {
        using var q = Command(db, """
            WITH pending AS (SELECT x.key, x.atom FROM desktop.settings d, json_tree(d.value) x
                WHERE d.key LIKE '%pending-project-deletions%'),
            ids(id) AS (SELECT key FROM pending WHERE typeof(key)='text'
                UNION SELECT atom FROM pending WHERE typeof(atom)='text')
            SELECT id FROM ids UNION SELECT metadata ->> '$."codex.localProjectId"' FROM projects WHERE id IN ids
            """);
        var ids = new HashSet<string>();
        using var rows = q.ExecuteReader();
        while (rows.Read()) if (!rows.IsDBNull(0)) ids.Add(rows.GetString(0));
        return ids;
    }

    static bool MatchesOwner(JsonObject p, string? owner)
    {
        if (p["retiredChatGptBacking"] != null || p["chatGptBackingRecoveryPending"] != null ||
            p["chatGptBacking"] is not JsonObject binding ||
            binding["userId"]?.GetValue<string>() is not string user || string.IsNullOrWhiteSpace(user) ||
            binding["accountId"]?.GetValue<string>() is not string account || string.IsNullOrWhiteSpace(account) ||
            string.IsNullOrWhiteSpace(binding["projectId"]?.GetValue<string>())) return false;
        if (p["chatGptBackingCreation"] is { } creation &&
            (creation["userId"]?.ToString() != user || creation["accountId"]?.ToString() != account)) return false;
        return owner == DesktopState.Owner(user, account);
    }

    static SqliteConnection Open(string path, bool readOnly)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            ForeignKeys = true, Pooling = false, DefaultTimeout = 2
        }.ConnectionString);
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    static SqliteCommand Command(SqliteConnection db, string sql, params object?[] args)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < args.Length; i++)
            command.Parameters.AddWithValue("$" + (char)('a' + i), args[i] ?? DBNull.Value);
        return command;
    }

    static string? Scalar(SqliteConnection db, string sql, params object?[] args)
    {
        using var command = Command(db, sql, args);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : (string)value;
    }

    static void Execute(SqliteConnection db, string sql, params object?[] args)
    {
        using var cmd = Command(db, sql, args);
        if (cmd.ExecuteNonQuery() != 1) throw Conflict();
    }

    static JsonNode? ReadOptional(SqliteConnection db, string key, string scope = "global") =>
        Scalar(db, "SELECT value FROM desktop.settings WHERE scope=$a AND key=$b", scope, key) is string s ? JsonNode.Parse(s) : null;
    static void Write(SqliteConnection db, string key, JsonNode value, string scope = "global")
    {
        Execute(db, "UPDATE desktop.settings SET value=$c WHERE scope=$a AND key=$b", scope, key, value.ToJsonString());
        if (!JsonNode.DeepEquals(value, ReadOptional(db, key, scope))) throw Conflict();
    }
}

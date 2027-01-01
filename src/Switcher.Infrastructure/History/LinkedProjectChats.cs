using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Switcher.Core.Paths;
using Switcher.Core.Switching;

namespace Switcher.Infrastructure.History;

// A ChatGPT-backed folder can be absent from the API sidebar even when its local
// assignments are intact. Only expose existing local Codex chats via Desktop.
public static class LinkedProjectChats
{
    public static IReadOnlyList<LocalChatLink> Read(SwitcherPaths paths, string? owner)
    {
        if (string.IsNullOrWhiteSpace(owner)) return [];
        var global = paths.DesktopStateDatabase;
        if (!File.Exists(global) || !File.Exists(paths.ProjectStateDatabase)) return [];
        using var settings = Open(global);
        using var query = settings.CreateCommand();
        query.CommandText = """
            SELECT key,value FROM settings WHERE scope='global' AND key IN
              ('local-projects','thread-project-assignments','thread-project-membership-host-ids','projectless-thread-ids')
            """;
        using var reader = query.ExecuteReader();
        var data = new Dictionary<string, JsonElement>();
        while (reader.Read()) data[reader.GetString(0)] = JsonSerializer.Deserialize<JsonElement>(reader.GetString(1));
        if (!data.TryGetValue("local-projects", out var projects) ||
            !data.TryGetValue("thread-project-assignments", out var assignments) ||
            !data.TryGetValue("thread-project-membership-host-ids", out var hosts)) return [];
        var excluded = data.TryGetValue("projectless-thread-ids", out var ids)
            ? ids.EnumerateArray().Select(x => x.GetString()).ToHashSet() : [];
        var linked = projects.EnumerateObject()
            .Where(p => p.Value.TryGetProperty("chatGptBacking", out var backing) && backing.ValueKind == JsonValueKind.Object
                && ApiProjectViews.MatchesOwner(JsonObject.Create(p.Value)!, owner)
                && p.Value.TryGetProperty("rootPaths", out var roots) && roots.EnumerateArray().Any(r => Directory.Exists(r.GetString())))
            .ToDictionary(p => p.Name, p => p.Value.GetProperty("name").GetString() ?? p.Name);
        if (linked.Count == 0) return [];
        using var state = Open(paths.ProjectStateDatabase);
        using var chats = state.CreateCommand();
        chats.CommandText = """
            SELECT id,substr(coalesce(nullif(name,''),title,''),1,64) FROM threads
            WHERE archived=0 AND source='vscode' AND thread_source='user' ORDER BY updated_at DESC
            """;
        using var rows = chats.ExecuteReader();
        var result = new List<LocalChatLink>();
        while (rows.Read())
        {
            var id = rows.GetString(0);
            if (!Guid.TryParseExact(id, "D", out var guid) || excluded.Contains(id) ||
                !hosts.TryGetProperty(id, out var host) || !ApiProjectViews.IsLocalHost(host.GetString(), paths.CodexHome) ||
                !assignments.TryGetProperty(id, out var assignment) ||
                (assignment.TryGetProperty("projectOrigin", out var origin) && origin.ValueKind != JsonValueKind.Null) ||
                !assignment.TryGetProperty("projectKind", out var kind) || kind.GetString() != "local" ||
                !assignment.TryGetProperty("projectId", out var project) ||
                !linked.TryGetValue(project.GetString() ?? "", out var name)) continue;
            var title = rows.GetString(1).ReplaceLineEndings(" ").Trim();
            result.Add(new(name, title.Length == 0 ? id : title, guid));
        }
        return result;
    }

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
        }.ConnectionString);
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }
}

using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Switcher;

sealed partial class Projects
{
    internal static string Index(string home) => Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME") is { Length: > 0 } path
        ? Path.GetFullPath(path) : home;
    internal static SqliteConnection ReadOnly(string path) => new(new SqliteConnectionStringBuilder {
        DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1
    }.ConnectionString);

    sealed record Assignment(string Thread, string? Previous, string? Project);

    List<Assignment> Assignments(SqliteConnection db, Account? owner, Dictionary<string, string> eligible,
        JsonObject? assignments, JsonObject? hosts, JsonArray? removedIds, bool legacy, bool infer, bool trust)
    {
        var result = new List<Assignment>();
        if (eligible.Count == 0 || (!infer && !trust && assignments?.Count is null or 0)) return result;
        var removed = removedIds?.Select(id => id?.ToString()).ToHashSet();
        using var query = Command(db, """
            WITH
            -- Explicit CLI opt-in only. Ambiguity at the most specific matching root excludes the chat.
            matching AS (
                SELECT t.id, r.project_id, length(rtrim(r.path,'\/')) depth
                FROM threads t JOIN project_roots r
                ON substr(replace(t.cwd,'/','\')||'\',1,length(rtrim(r.path,'\/'))+1)
                    =replace(rtrim(r.path,'\/'),'/','\')||'\' COLLATE NOCASE
                WHERE $c AND t.project_id IS NULL AND t.archived=0
                  AND replace(r.path,'/','\') GLOB '[A-Za-z]:\*' AND length(rtrim(r.path,'\/'))>2
            ),
            candidates AS (
                SELECT m.id, min(m.project_id) project_id FROM matching m
                WHERE m.depth=(SELECT max(n.depth) FROM matching n WHERE n.id=m.id)
                GROUP BY m.id HAVING count(DISTINCT m.project_id)=1
            )
            SELECT t.id,t.project_id,c.project_id
            FROM threads t LEFT JOIN candidates c ON c.id=t.id
            WHERE t.archived=0 AND t.attached_thread_parent_id IS NULL
              AND (t.project_id IS NULL OR $d)
              AND (t.thread_source IS NULL OR t.thread_source='user')
              AND t.source IN ('vscode','cli','appServer') AND t.agent_role IS NULL
              AND (t.creator_user_id IS NULL OR t.creator_user_id=$a)
              AND (t.creator_account_id IS NULL OR t.creator_account_id=$b)
            """, owner?.User, owner?.Workspace, infer, trust);
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            string id = rows.GetString(0);
            if (!Guid.TryParse(id, out _)) continue;
            string? previous = rows.IsDBNull(1) ? null : rows.GetString(1);
            string? host = hosts?[id]?.ToString();
            if (host != "local" && !string.Equals(host, Host, StringComparison.OrdinalIgnoreCase) &&
                (hosts?.ContainsKey(id) == true || previous != null || !legacy && (!infer || rows.IsDBNull(2)))) continue;
            if (previous != null && (!trust || !eligible.ContainsValue(previous))) continue;

            if (removed?.Contains(id) == true)
            {
                if (previous != null && assignments?.ContainsKey(id) != true) result.Add(new(id, previous, null));
                continue;
            }
            if (assignments?.ContainsKey(id) == true)
            {
                var item = assignments[id] as JsonObject;
                if (item?["projectKind"]?.ToString() == "local" && item["projectOrigin"] == null &&
                    item["projectId"]?.ToString() is string local && eligible.TryGetValue(local, out var project) &&
                    previous != project) result.Add(new(id, previous, project));
            }
            else if (infer && !rows.IsDBNull(2) && eligible.ContainsValue(rows.GetString(2)))
                result.Add(new(id, null, rows.GetString(2)));
        }
        return result;
    }
}

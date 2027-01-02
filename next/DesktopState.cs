using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace Switcher;

// Older desktop installations use one JSON file. Never consult it after SQLite migration.
static class DesktopState
{
    public static string Owner(string user, string account) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { user, account })));
    public static string? Owner(Account? account) => account == null ? null : Owner(account.User, account.Workspace);
    const string EnvelopeKey = "electron-account-renderer-state-v1";
    const string AtomsKey = "electron-persisted-atom-state";
    const string WelcomeKey = "electron:onboarding-welcome-v2-role-state";
    static readonly string[] ScopedGlobals =
    [
        "active-workspace-roots", "electron-saved-workspace-roots", "local-projects",
        "app-server-project-id-by-legacy-project-id-by-host", "app-server-projects-migration-by-host",
        "selected-project", "project-appearances", "pinned-thread-ids",
        "app-server-migrated-pinned-thread-ids-by-host", "sidebar-project-thread-orders",
        "thread-project-assignments", "thread-project-membership-host-ids", "thread-writable-roots",
        "thread-workspace-root-hints", "thread-projectless-output-directories",
        "projectless-thread-ids", "project-order", "remote-project-connection-backfill-completed",
        "queued-follow-ups"
    ];
    static readonly string[] SharedGlobals =
    [
        "active-workspace-roots", "electron-saved-workspace-roots", "local-projects",
        "app-server-project-id-by-legacy-project-id-by-host", "app-server-projects-migration-by-host",
        "project-appearances", "sidebar-project-thread-orders", "thread-project-assignments",
        "thread-project-membership-host-ids", "thread-writable-roots", "thread-workspace-root-hints",
        "thread-projectless-output-directories", "projectless-thread-ids", "project-order"
    ];
    static readonly string[] DeviceAtoms =
    [
        "last_completed_onboarding", "electron:onboarding-projectless-completed",
        "electron:bedrock-govcloud-guidance-acknowledged", "ctrl-tab-shortcut-notice-shown",
        "number-shortcut-notice-shown", "thread-sort-key"
    ];
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static string Catalog(string home, string? owner)
    {
        if (LocalFile.Read(Path.Combine(home, ".codex-global-state.json")) is not { } bytes)
            throw new IOException("本地项目库尚未就绪。");
        var root = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("桌面记录格式异常。");
        if (!root.ContainsKey("local-projects") && owner != null &&
            root[EnvelopeKey]?["inactive"]?[owner]?["globals"] is JsonObject saved) return saved.ToJsonString();
        return root.ToJsonString();
    }

    public static string Prepare(string home, string data, string? source, string? target, bool scan = false)
    {
        if (File.Exists(Path.Combine(home, ".codex-global-state.sqlite")))
            return scan ? " 桌面使用 SQLite，忽略旧版 JSON。" : "";
        string path = Path.Combine(home, ".codex-global-state.json");
        if (LocalFile.Read(path) is not { } original) return scan ? " 未找到旧版桌面状态。" : "";
        var root = JsonNode.Parse(original) as JsonObject ?? throw new InvalidDataException("桌面状态格式异常。");
        ValidateJsonShape(root, "desktop");
        ValidateGlobalTypes(root);
        var archivePath = Path.Combine(data,"renderer.dpapi");
        var previous = LocalFile.Read(archivePath);
        var profiles = previous == null ? new JsonObject() :
            JsonNode.Parse(ProtectedData.Unprotect(previous, null, DataProtectionScope.CurrentUser)) as JsonObject ?? throw new InvalidDataException("桌面备份格式异常。");
        var before = profiles.DeepClone();
        var originalRoot = root.DeepClone();
        var atoms = root[AtomsKey]?.AsObject() ?? new JsonObject();
        var globals = Select(root, ScopedGlobals.Except(SharedGlobals));
        if (root[EnvelopeKey] is JsonObject envelope)
        {
            if (!envelope.ContainsKey("owner") || envelope["inactive"] is not JsonObject inactive)
                throw new InvalidDataException("无法识别桌面账号状态。");
            foreach (var (id, value) in inactive)
            {
                ValidateOwner(id);
                var saved = ValidateProfile(value);
                var shared = saved["globals"]!.AsObject();
                if (id == (target ?? source) && !root.ContainsKey("local-projects") && shared["local-projects"] != null)
                    foreach (var key in SharedGlobals)
                        if (!root.ContainsKey(key) && shared.ContainsKey(key)) root[key] = shared[key]?.DeepClone();
                profiles[id] = MakeProfile(saved["atoms"]!.AsObject(),
                    Select(saved["globals"]!.AsObject(), ScopedGlobals.Except(SharedGlobals)));
            }
            source = envelope["owner"]?.GetValue<string>();
            if (string.IsNullOrEmpty(source)) source = null;
            else ValidateOwner(source);
            root.Remove(EnvelopeKey);
        }
        else if (root[EnvelopeKey] != null) throw new InvalidDataException("未知桌面状态格式。");
        profiles[source ?? "api"] = MakeProfile(atoms, globals);
        var profile = profiles[target ?? "api"] is { } valueForTarget ? ValidateProfile(valueForTarget) : MakeProfile(new(), new());
        var next = profile["atoms"]!.DeepClone().AsObject();
        foreach (var key in DeviceAtoms) if (atoms.ContainsKey(key)) next[key] = atoms[key]?.DeepClone();
        if (atoms[WelcomeKey]?["completedConversationalOnboarding"]?.GetValue<bool>() == true)
        {
            next[WelcomeKey] = atoms[WelcomeKey]?.DeepClone();
            next["electron:onboarding-welcome-pending"] = false;
        }
        foreach (var key in ScopedGlobals.Except(SharedGlobals))
            if (profile["globals"]!.AsObject().TryGetPropertyValue(key, out var item)) root[key] = item?.DeepClone();
            else root.Remove(key);
        root[AtomsKey] = next;
        ValidateGlobalTypes(root);
        var changed = !JsonNode.DeepEquals(root,originalRoot);
        if (!changed && JsonNode.DeepEquals(before,profiles)) return "";
        if (scan) return " 可整理旧版桌面账号状态。";
        byte[] Protect(byte[] bytes) => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        var state = Protect(JsonSerializer.SerializeToUtf8Bytes(profiles));
        var bak = LocalFile.Read(path + ".bak");
        var copy = Protect(JsonSerializer.SerializeToUtf8Bytes(new { original, bak, previous }));
        LocalFile.Replace(Path.Combine(data,$"desktop-{DateTime.UtcNow.Ticks}.dpapi"),null,copy);
        LocalFile.Replace(archivePath,previous,state);
        try
        {
            if (changed)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions);
                LocalFile.Replace(path, original, bytes);
                try { LocalFile.Replace(path + ".bak",bak,bytes); }
                catch { LocalFile.Replace(path,bytes,original); throw; }
            }
        }
        catch { LocalFile.Replace(archivePath,state,previous); throw; }
        return " 已备份并整理旧版桌面状态。";
    }

    static JsonObject ValidateProfile(JsonNode? node)
    {
        if (node is not JsonObject profile || profile["atoms"] is not JsonObject || profile["globals"] is not JsonObject) throw new InvalidDataException("Desktop renderer profile 结构无效。");
        ValidateJsonShape(profile, "renderer profile");
        foreach (var key in ((JsonObject)profile["globals"]!).Select(item => item.Key))
            if (!ScopedGlobals.Contains(key, StringComparer.Ordinal)) throw new InvalidDataException("未知 Desktop 账号专属状态字段；停止修改以保护数据。");
        return profile;
    }

    static JsonObject MakeProfile(JsonObject atoms, JsonObject globals) => new() { ["atoms"] = atoms.DeepClone(), ["globals"] = globals.DeepClone() };

    static JsonObject Select(JsonObject source, IEnumerable<string> keys)
    {
        var target = new JsonObject();
        foreach (var key in keys) if (source.ContainsKey(key)) target[key] = source[key]?.DeepClone();
        return target;
    }
    static void ValidateGlobalTypes(JsonObject root)
    {
        foreach (var key in new[] { "active-workspace-roots", "electron-saved-workspace-roots", "project-order", "projectless-thread-ids", "pinned-thread-ids" })
            if (root[key] is not null && root[key] is not JsonArray) throw new InvalidDataException($"Codex Desktop global state 的 {key} 字段必须是数组。");
        if (root["local-projects"] is not null && root["local-projects"] is not JsonObject) throw new InvalidDataException("Codex Desktop local-projects 字段必须是对象。");
    }

    static void ValidateJsonShape(JsonNode? node, string location)
    {
        if (node is JsonObject obj)
        {
            if (obj.Count == 1 && obj.TryGetPropertyValue("Length", out var length) && length is JsonValue && length.GetValueKind() == JsonValueKind.Number) throw new InvalidDataException($"检测到已知的损坏标量 {location}；未覆盖源文件。");
            foreach (var (key, value) in obj) ValidateJsonShape(value, location + "." + key);
        }
        else if (node is JsonArray array) foreach (var value in array) ValidateJsonShape(value, location + "[]");
    }

    static void ValidateOwner(string owner) { if (!System.Text.RegularExpressions.Regex.IsMatch(owner, "^[a-f0-9]{64}$")) throw new InvalidDataException("Desktop renderer owner 格式无效。"); }
}

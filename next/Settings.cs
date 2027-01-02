using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Tomlyn;
using Tomlyn.Model;

namespace Switcher;

// Keep named provider definitions and unrelated preferences. Both modes route through openai.
sealed class Settings(string home)
{
    const string Header = "# Codex Switcher ";
    readonly string path = Path.Combine(home, "config.toml");
    static readonly UTF8Encoding Utf8 = new(false, true);

    public string? Read() => LocalFile.Read(path) is { } bytes ? Utf8.GetString(bytes) : null;

    static string Body(string? text) => text?.TrimStart('\uFEFF') ?? "";
    public static string? Active(string? text) => FindMarker(Body(text)).Id;

    // A marker inside a multiline instruction is plain text. Locate the real root setting first.
    static (string? Id, int Offset) FindMarker(string body)
    {
        if (!body.Contains(Header)) return default;
        var doc = Toml.Parse(body);
        if (doc.HasErrors) throw new InvalidDataException("请检查 config.toml 格式及重复设置。");
        var lines = body.Split('\n');
        foreach (var setting in doc.KeyValues)
        {
            int i = setting.Key!.Span.Start.Line;
            if (i == 0 || !lines[i].StartsWith("forced_login_method", StringComparison.Ordinal) ||
                !lines[i-1].StartsWith(Header, StringComparison.Ordinal)) continue;
            string id = lines[i-1][Header.Length..].Trim().Split(' ')[0];
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("助手的连接标记不完整。");
            return (id, lines.Take(i-1).Sum(line => line.Length + 1));
        }
        return default;
    }

    // A v0.3 API setting has no marker. Only detach a verified old endpoint
    // and its own model catalog. Use root syntax positions to preserve other tables.
    public static string Detach(string current, string url, string? catalog)
    {
        var body = Body(current);
        var doc = Toml.Parse(body);
        if (doc.HasErrors) throw new InvalidDataException("请检查 config.toml 格式。");
        var values = Toml.ToModel(doc);
        if (!values.TryGetValue("openai_base_url", out var address) || address is not string endpoint ||
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.AbsoluteUri.TrimEnd('/') != url)
            throw new InvalidDataException("旧版服务地址已变化，请核对连接。");
        string?[] lines = body.Split('\n');
        foreach (var item in doc.KeyValues)
        {
            var key = item.Key!.ToString().Trim().Trim('"', '\'');
            if (key != "openai_base_url" && !(key == "model_catalog_json" && catalog != null &&
                values.TryGetValue(key, out var path) && string.Equals(path as string, catalog, StringComparison.OrdinalIgnoreCase))) continue;
            int at = item.Key.Span.Start.Line;
            if (at != item.Value!.Span.End.Line) throw new InvalidDataException("旧版服务设置跨行，请核对配置。");
            var line = lines[at]!;
            int comment = line.IndexOf('#', Math.Min(line.Length, item.Value.Span.End.Column + 1));
            lines[at] = comment < 0 ? null : line[comment..];
        }
        return current[..(current.Length - body.Length)] + string.Join('\n', lines.Where(l => l != null));
    }

    public static bool Matches(string? current, Api api)
    {
        var table = Toml.ToModel(Body(current));
        return table["openai_base_url"] as string == api.Url && table["forced_login_method"] as string == "api"
            && (table.TryGetValue("model_provider", out var provider) ? provider as string : "openai") == "openai";
    }

    public static bool UsesDefault(string? current) =>
        !Toml.ToModel(Body(current)).TryGetValue("model_provider", out var provider) || provider as string == "openai";

    public static string? Plan(string? current, Api? target, bool restoring = false)
    {
        string body = Body(current);
        string bom = current?.StartsWith('\uFEFF') == true ? "\uFEFF" : "";
        var managed = FindMarker(body);
        if (managed.Id != null)
        {
            int at = managed.Offset;
            string[] parts = body[at..].Split('\n', 4);
            if (parts.Length != 4 || parts[1].Trim() != "forced_login_method = \"api\"" ||
                !parts[2].StartsWith("openai_base_url = \"", StringComparison.Ordinal) || !parts[2].TrimEnd().EndsWith('"'))
                throw new InvalidDataException("助手管理的服务设置已被修改，已保留现场。");
            body = body[..at] + parts[3];
            current = body.Length == 0 && parts[0].TrimEnd().EndsWith(" new") ? null : bom + body;
        }
        TomlTable table;
        try { table = Toml.ToModel(body); }
        catch (TomlException) { throw new InvalidDataException("请检查 config.toml 格式及重复设置。"); }
        if (table.ContainsKey("openai_base_url") || table.ContainsKey("profile") ||
            table.TryGetValue("model_providers", out var providers) && providers is TomlTable p && p.ContainsKey("openai"))
            throw new InvalidDataException("请先在 Codex 恢复默认官方服务，助手不会覆盖其他服务设置。");
        if (table.TryGetValue("model_provider", out var provider) && provider as string != "openai")
        {
            var value = Toml.Parse(body).KeyValues.SingleOrDefault(k => k.Key?.ToString().Trim().Trim('"', '\'') == "model_provider")?.Value;
            if (value == null || value.Span.Start.Line != value.Span.End.Line || provider is not string)
                throw new InvalidDataException("无法定位默认模型服务，请先在 Codex 中选择 openai。");
            var lines = body.Split('\n');
            ref var line = ref lines[value.Span.Start.Line];
            int end = 0;
            foreach (var rune in line.EnumerateRunes().Take(value.Span.End.Column + 1)) end += rune.Utf16SequenceLength;
            line = line[..value.Span.Start.Column] + "\"openai\"" + line[end..];
            body = string.Join('\n', lines);
            if (Toml.ToModel(body)["model_provider"] as string != "openai") throw new InvalidDataException("未能统一模型服务。");
            current = bom + body;
        }
        if (target == null && !restoring) return current;
        if (table.ContainsKey("forced_login_method") || table.ContainsKey("forced_chatgpt_workspace_id") ||
            table.TryGetValue("cli_auth_credentials_store", out var store) && store as string != "file")
            throw new InvalidDataException("当前登录方式或工作区受限，无法使用文件方式切换 API。");
        if (target == null) return current;
        string marker = Header + target.Id + (current == null ? " new" : "");
        return bom + marker + "\r\nforced_login_method = \"api\"\r\nopenai_base_url = " +
            JsonSerializer.Serialize(target.Url) + "\r\n" + body;
    }

    // Keep preferences saved by the desktop since the switch. Only splice our own service block.
    public static string? Revert(string? current, string? after, string? before)
    {
        static string Block(string? text)
        {
            var body = Body(text);
            var marker = FindMarker(body);
            if (marker.Id == null) return "";
            var lines = body[marker.Offset..].Split('\n', 4);
            return string.Join('\n', lines.Take(3)) + "\n";
        }
        var block = Block(before);
        var prior = Toml.ToModel(Body(before));
        if (block == "" && prior.TryGetValue("openai_base_url", out var url) && url is string endpoint)
        {
            // v0.3.27 wrote these two root settings without a switcher marker.
            string? catalog = prior.TryGetValue("model_catalog_json", out var c) ? c as string : null;
            before = Detach(before!, endpoint.TrimEnd('/'), catalog);
            block = $"openai_base_url = {JsonSerializer.Serialize(endpoint)}\r\n";
            if (catalog != null && !Toml.ToModel(Body(current)).ContainsKey("model_catalog_json"))
                block += $"model_catalog_json = {JsonSerializer.Serialize(catalog)}\r\n";
        }
        if (Block(current) != Block(after) || !UsesDefault(current) || !UsesDefault(before) ||
            Plan(before, null) != Plan(after, null))
            throw new IOException("服务设置已改变，保留当前配置与恢复记录。");
        var prefs = Plan(current, null, true);
        if (block == "") return prefs;
        return (prefs?.StartsWith('\uFEFF') == true ? "\uFEFF" : "") + block + Body(prefs);
    }

    public void CheckWritable() { if (File.Exists(path)) LocalFile.Check(path); }

    public void Replace(string? expected, string? next) =>
        LocalFile.Replace(path, expected == null ? null : Utf8.GetBytes(expected), next == null ? null : Utf8.GetBytes(next));
}

static class LocalFile
{
    public static byte[]? Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
    }

    public static void Check(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("文件为只读或链接，请先核对位置和写入权限。");
        using var probe = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    public static void Replace(string path, byte[]? expected, byte[]? next)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (next != null)
            {
                var acl = new FileSecurity();
                acl.SetAccessRuleProtection(true, false);
                using var user = WindowsIdentity.GetCurrent();
                acl.AddAccessRule(new FileSystemAccessRule(user.User!, FileSystemRights.FullControl, AccessControlType.Allow));
                using var file = new FileInfo(temp).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, acl);
                file.Write(next);
                file.Flush(true);
            }
            if (expected != null) Check(path);
            if (!Equal(Read(path), expected)) throw new IOException("文件已被其他程序修改，已停止写入。");
            if (next == null) File.Delete(path);
            else if (expected == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
        }
        finally { File.Delete(temp); }
    }

    public static bool Equal(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);
}

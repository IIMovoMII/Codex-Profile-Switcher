using System.Text;
using System.Text.Json;
using Tomlyn.Syntax;
using Tomlyn.Model;
using Switcher.Core.Configuration;
using Switcher.Core.Profiles;
using Switcher.Core.Switching;

namespace Switcher.Infrastructure.Configuration;

public sealed class TomlConfigEditor : IConfigEditor
{
    public string BuildModeConfiguration(string currentText, ProfileKind targetKind, string? baseUrl, string? catalogPath, EffectiveSettings settings)
    {
        if (targetKind == ProfileKind.Api && string.IsNullOrWhiteSpace(baseUrl)) throw new InvalidDataException("API 模式缺少中转地址。");
        var document = Parse(currentText);
        var model = Tomlyn.Toml.ToModel(document);
        var api = targetKind == ProfileKind.Api;
        var desired = new Dictionary<string, object?>
        {
            ["model_provider"] = "openai",
            ["openai_base_url"] = api ? baseUrl : null,
            ["model_catalog_json"] = api && !string.IsNullOrWhiteSpace(catalogPath) ? Path.GetFullPath(catalogPath) : null,
            ["cli_auth_credentials_store"] = "file"
        };
        if (settings.Model is not null) desired["model"] = settings.Model;
        if (settings.ContextWindow is int context) desired["model_context_window"] = (long)context;

        // Use parser locations, never treat a line inside a multiline value as a setting.
        var lines = currentText.Split('\n');
        var newline = currentText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var edits = new Dictionary<int, string?>();
        var additions = new Dictionary<int, List<string>>();
        var end = lines.Length - (lines[^1].Length == 0 ? 1 : 0);
        var firstTable = document.Tables.FirstOrDefault()?.OpenBracket!.Span.Start.Line ?? end;
        void Set(IEnumerable<KeyValueSyntax> items, TomlTable values, string key, object? value, int insert)
        {
            var item = items.FirstOrDefault(x => SimpleName(x.Key) == key);
            if (values.TryGetValue(key, out var existing) && Equals(existing, value)) return;
            if (item is null && values.ContainsKey(key)) throw new InvalidDataException($"无法安全编辑复合配置项 {key}。");
            if (item is null && value is null) return;
            var assignment = $"{key} = {JsonSerializer.Serialize(value)}";
            if (item is null)
            {
                if (!additions.TryGetValue(insert, out var list)) additions[insert] = list = [];
                list.Add(assignment);
                return;
            }
            var start = item.Key!.Span.Start.Line;
            var last = item.Value!.Span.End.Line;
            var comment = AssignmentComment(lines[last], item.Value!.Span.End.Column + 1);
            if (value is null && comment.Length == 0) edits[start] = null;
            else edits[start] = (value is null ? comment.TrimStart() : assignment + comment) + (lines[last].EndsWith('\r') ? "\r" : "");
            for (var i = start + 1; i <= last; i++) edits[i] = null;
        }
        foreach (var (key, value) in desired) Set(document.KeyValues, model, key, value, firstTable);
        if (settings.Proxy != ProxyPolicy.Preserve)
        {
            var system = settings.Proxy == ProxyPolicy.System;
            var features = document.Tables.FirstOrDefault(t => SimpleName(t.Name) == "features");
            if (features is not null && model["features"] is TomlTable table)
                Set(features.Items, table, "respect_system_proxy", system, features.OpenBracket!.Span.Start.Line + 1);
            else if (model.TryGetValue("features", out var compound))
            {
                if (compound is not TomlTable inline || !inline.TryGetValue("respect_system_proxy", out var proxy) || !Equals(proxy, system))
                    throw new InvalidDataException("无法安全编辑内联或点号形式的 features，请使用 [features] 表。");
            }
            else
            {
                if (!additions.TryGetValue(end, out var list)) additions[end] = list = [];
                list.Add("[features]");
                list.Add($"respect_system_proxy = {JsonSerializer.Serialize(system)}");
            }
        }
        if (edits.Count == 0 && additions.Count == 0) return currentText;
        var result = new List<string>();
        for (var i = 0; i <= end; i++)
        {
            if (additions.TryGetValue(i, out var extra)) result.AddRange(extra.Select(line => line + newline));
            if (i == end) break;
            var line = edits.TryGetValue(i, out var replacement) ? replacement : lines[i];
            if (line is null) continue;
            result.Add(line + (i < lines.Length - 1 ? "\n" : newline));
        }
        var text = string.Concat(result);
        if (!currentText.EndsWith('\n') && text.EndsWith(newline, StringComparison.Ordinal)) text = text[..^newline.Length];
        var output = Tomlyn.Toml.ToModel(Parse(text));
        foreach (var (key, value) in desired)
            if (!Equals(output.TryGetValue(key, out var actual) ? actual : null, value))
                throw new InvalidDataException($"写入前校验失败：{key}");
        return text;
    }

    private static string? SimpleName(KeySyntax? key) => key is not null && !key.DotKeys.Any() ? key.Key switch
    {
        BareKeySyntax bare => bare.Key!.Text,
        StringValueSyntax quoted => quoted.Value,
        _ => null
    } : null;

    private static string AssignmentComment(string line, int afterValue)
    {
        // Tomlyn counts Unicode scalars, while .NET string indices use UTF-16.
        var offset = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (afterValue-- == 0) break;
            offset += rune.Utf16SequenceLength;
        }
        return line.AsSpan(offset).TrimStart().StartsWith("#") ? line[offset..].TrimEnd('\r') : "";
    }

    public void ValidateSyntax(string text) => Parse(text);

    private static DocumentSyntax Parse(string text)
    {
        try
        {
            var document = Tomlyn.Toml.Parse(text, "config.toml");
            if (document.HasErrors) throw new InvalidDataException(document.Diagnostics.ToString());
            return document;
        }
        catch (Tomlyn.TomlException ex) { throw new InvalidDataException($"config.toml 语法无效：{ex.Message}", ex); }
    }

    public string? GetTopLevel(string text, string key)
    {
        var model = Tomlyn.Toml.ToModel(Parse(text));
        return model.TryGetValue(key, out var value)
            ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }
}

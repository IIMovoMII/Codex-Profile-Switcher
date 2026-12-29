using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Infrastructure.History;

// Only the observed relay compaction format. Never inspect message text for tokens.
internal sealed class CompactionConversion
{
    public int Count { get; private set; }

    private static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Candidate(JsonElement item) => Text(item, "type") == "compaction" &&
        Text(item, "encrypted_content")?.StartsWith("cqs-", StringComparison.Ordinal) == true;

    public static bool HasCandidate(JsonElement root) => Text(root, "type") == "compacted" &&
        root.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object &&
        payload.TryGetProperty("replacement_history", out var history) && history.ValueKind == JsonValueKind.Array &&
        history.EnumerateArray().Any(Candidate);

    public string ConvertIfNeeded(JsonElement root, string line)
    {
        if (!HasCandidate(root)) return line;
        var payload = root.GetProperty("payload");
        var history = payload.GetProperty("replacement_history");
        var last = history.GetArrayLength() - 1;
        if (!Candidate(history[last]) || history.EnumerateArray().Count(Candidate) != 1 ||
            !payload.TryGetProperty("replacement_history_metadata", out var metadata) ||
            metadata.ValueKind != JsonValueKind.Array || metadata.GetArrayLength() != last + 1 ||
            metadata[last].ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("retained_context", out var retained) || retained.ValueKind != JsonValueKind.Object ||
            !retained.TryGetProperty("assistant_messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
            throw Unsupported();

        var complete = messages.EnumerateArray().Where(m => Text(m, "text") is { Length: > 0 } &&
            m.TryGetProperty("complete", out var flag) && flag.ValueKind == JsonValueKind.True).ToArray();
        var answers = complete.Where(m => Text(m, "phase") == "final_answer").TakeLast(8).ToArray();
        if (answers.Length == 0) answers = complete.TakeLast(1).ToArray();
        if (answers.Length == 0) throw Unsupported();

        var meta = JsonNode.Parse(metadata[last].GetRawText())!.AsObject();
        meta.Remove("compaction_without_file_error_sources");
        meta.Remove("compaction_model_hash");
        var updated = line;
        if (meta.Count != metadata[last].EnumerateObject().Count())
            updated = ReplaceUnique(line, metadata[last].GetRawText(), meta.ToJsonString());
        var replacement = JsonSerializer.Serialize(new
        {
            type = "message", role = "assistant",
            content = new[] { new { type = "output_text", text = string.Join("\n\n", answers.Select(m => Text(m, "text"))) } }
        });
        updated = ReplaceUnique(updated, history[last].GetRawText(), replacement);
        Count++;
        // Keep existing pagination boundaries whenever possible. Longer lines use normal offset remapping.
        var padding = Encoding.UTF8.GetByteCount(line) - Encoding.UTF8.GetByteCount(updated);
        return padding > 0 ? updated + new string(' ', padding) : updated;
    }

    private static string ReplaceUnique(string line, string original, string replacement)
    {
        var start = line.IndexOf(original, StringComparison.Ordinal);
        if (start < 0 || start != line.LastIndexOf(original, StringComparison.Ordinal)) throw Unsupported();
        return line.Remove(start, original.Length).Insert(start, replacement);
    }

    private static InvalidDataException Unsupported() =>
        new("无法安全定位加密摘要或缺少完整的留存答复，已停止切换并保留原聊天。");
}

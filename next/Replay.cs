using Microsoft.Data.Sqlite;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Switcher;

// Only model input is portable. UI events, tool call pairs and retained sources have their own IDs.
static class Replay
{
    static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
    static string? Text(JsonElement obj, string key) =>
        Field(obj, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    static bool EncryptedSummary(JsonElement item) => Text(item, "type") is "compaction" or "context_compaction" &&
        !string.IsNullOrWhiteSpace(Text(item, "encrypted_content"));

    static bool OptionalId(JsonElement item) => Text(item, "type") switch
    {
        "message" or "agent_message" or "additional_tools" or "function_call" or "function_call_output" or
        "custom_tool_call" or "custom_tool_call_output" or "local_shell_call" or "tool_search_call" or
        "tool_search_output" or "web_search_call" or "image_generation_call" or "context_compaction" => true,
        "reasoning" or "compaction" => !string.IsNullOrWhiteSpace(Text(item, "encrypted_content")) ||
            Field(item, "content") is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0,
        _ => false
    };

    static bool IsObject(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object;
    }

    // Some relays save assistant replies as input_text. Only fix the type on
    // actual text parts. Preserve tool arguments, other media and literal text.
    static string? CorrectText(JsonElement item, JsonElement content)
    {
        var expected = Text(item, "role") switch
        {
            "assistant" => "output_text",
            "developer" or "system" or "user" => "input_text",
            _ => null
        };
        if (expected == null || content.ValueKind != JsonValueKind.Array) return null;
        bool Wrong(JsonElement part) => Text(part, "type") is "text" or "input_text" or "output_text" &&
            Text(part, "type") != expected && Text(part, "text") != null;
        if (!content.EnumerateArray().Any(Wrong)) return null;
        return "[" + string.Join(',', content.EnumerateArray().Select(part => !Wrong(part) ? part.GetRawText() :
            "{" + string.Join(',', part.EnumerateObject().Select(p => p.NameEquals("type")
                ? $"\"type\":\"{expected}\"" : p.ToString())) + "}")) + "]";
    }

    // Parse the original bytes so offsets refer to the exact JSON token, even when values repeat.
    static (byte[]? Changed, int Summaries, int Attachments, int Excerpts, int Pending, int Formats) Edit(byte[] source, Chat chat, bool portable, string home)
    {
        var patches = new List<(int Start, int Length, byte[]? Value)>();
        int growth = 0;
        bool fixedOffsets = chat.Parent != null;
        int summaries = 0, attachments = 0, excerpts = 0, pending = 0, formats = 0;
        var standalone = new HashSet<string>();
        var converted = new HashSet<string>();
        long ordinal = 0, inherited = 0, priorOrdinal = -1;
        bool paginated = false;
        string? session = null;
        var edits = new List<(int Start, int Length, byte[] Value)>();
        int start = source.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        bool header = false;
        while (start < source.Length)
        {
            int newline = Array.IndexOf(source, (byte)'\n', start);
            int end = newline < 0 ? source.Length : newline;
            if (end > start && source[end - 1] == '\r') end--;
            var line = source.AsMemory(start, end - start);
            int offset = start;
            start = newline < 0 ? source.Length : newline + 1;
            if (line.Span.Trim(" \t"u8).IsEmpty) continue;
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = doc.RootElement;
            var payload = Field(root, "payload");
            fixedOffsets |= Field(root, "ordinal").ValueKind != JsonValueKind.Undefined ||
                Text(root, "type") == "session_meta" && (Text(payload, "history_mode") != null ||
                Field(payload, "history_base").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null));
            var type = Text(root, "type");
            if (!header && Text(payload, "history_mode") == "paginated")
            {
                paginated = true;
                var name = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(chat.Path),
                    @"^rollout-\d{4}-\d\d-\d\dT\d\d-\d\d-\d\d-([0-9a-f-]{36})(?:_[0-9a-f-]{36})?\.jsonl$");
                if (name.Success && name.Groups[1].Value != chat.Id.ToString("D")) throw new InvalidDataException();
            }
            if (paginated || chat.Parent != null)
            {
                var number = Field(root, "ordinal");
                if (number.ValueKind != JsonValueKind.Number || !number.TryGetInt64(out var position) ||
                    position <= priorOrdinal || chat.Parent != null && position != ordinal)
                    throw new InvalidDataException();
                priorOrdinal = position;
                if (type == "event_msg" && Text(payload, "thread_id") is { Length: > 0 } origin &&
                    origin != chat.Id.ToString("D") && (chat.Parent == null || ordinal >= inherited || origin != chat.Parent.Value.ToString("D")))
                    throw new InvalidDataException();
            }
            edits.Clear();
            void Replace(JsonElement token, byte[] value)
            {
                var raw = JsonMarshal.GetRawUtf8Value(token);
                if (!line.Span.Overlaps(raw, out int at)) throw new InvalidDataException();
                edits.Add((at, raw.Length, value));
            }
            void Clear(JsonElement item, bool replacement = false)
            {
                var kind = Text(item, "type");
                var id = Field(item, "id");
                var content = Field(item, "content");
                var envelope = Field(item, "encrypted_content");
                var args = Field(item, "encrypted_function_args");
                bool opaque = envelope.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
                bool protectedArgs = args.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
                bool clear = id.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
                if (clear && id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))
                    throw new InvalidDataException();

                // A detached reasoning item (including one with a visible summary) can still be
                // rejected. Keep its local fields and UI events but omit it from model replay.
                bool duplicateSummary = !replacement && EncryptedSummary(item);
                if (duplicateSummary) standalone.Add(Text(item, "encrypted_content")!);
                var corrected = kind == "message" ? CorrectText(item, content) : null;
                if (corrected != null) formats++;
                bool skipReplay = duplicateSummary || kind == "reasoning" && (opaque || clear ||
                    Field(item, "summary").ValueKind == JsonValueKind.Array);
                bool adjust = opaque || protectedArgs || skipReplay;
                if (adjust && !portable) pending++;
                if (clear && !OptionalId(item) && !(skipReplay && portable))
                {
                    if (!replacement && kind == "reasoning" && !opaque) return;
                    throw new InvalidDataException();
                }
                if (adjust && portable)
                {
                    // Only drop optional envelopes on supported items with plain replay data.
                    bool plain = kind switch
                    {
                        "reasoning" or "compaction" or "context_compaction" => skipReplay,
                        "message" => content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(c =>
                            Text(c, "type") is "text" or "input_text" or "output_text" && !string.IsNullOrWhiteSpace(Text(c, "text"))),
                        "function_call" => Text(item, "call_id") != null && Text(item, "name") != null &&
                            Text(item, "arguments") is { } json && IsObject(json),
                        "custom_tool_call" => Text(item, "call_id") != null && Text(item, "name") != null && Text(item, "input") != null,
                        "local_shell_call" or "web_search_call" => Field(item, "action").ValueKind == JsonValueKind.Object,
                        "tool_search_call" => Field(item, "arguments").ValueKind == JsonValueKind.Object,
                        "image_generation_call" => !string.IsNullOrEmpty(Text(item, "result")),
                        _ => false
                    };
                    if (!plain || protectedArgs && kind != "function_call") throw new InvalidDataException();
                    attachments++;
                }
                else if (!clear && corrected == null) return;

                // Short relay IDs and optional properties may be smaller than the literal null.
                if (corrected != null || adjust && portable || id.ValueKind == JsonValueKind.Number || JsonMarshal.GetRawUtf8Value(id).Length < 4)
                {
                    var parts = item.EnumerateObject().Where(p => !p.NameEquals("id") &&
                        !(portable && (p.NameEquals("encrypted_content") || p.NameEquals("encrypted_function_args"))))
                        .Select(p => corrected != null && p.NameEquals("content") ? "\"content\":" + corrected :
                            skipReplay && portable && p.NameEquals("type") ? "\"type\":\"other\"" : p.ToString());
                    Replace(item, Encoding.UTF8.GetBytes("{" + string.Join(',', parts) + "}"));
                }
                else Replace(id, "null"u8.ToArray());
            }
            void Normalize(JsonElement token)
            {
                if (token.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || token.ValueEquals("openai")) return;
                // Short names cannot expand in place. Codex reads the index and records openai on resume.
                if (JsonMarshal.GetRawUtf8Value(token).Length + line.Length - line.Span.TrimEnd(" \t"u8).Length < 8) return;
                Replace(token, "\"openai\""u8.ToArray());
            }
            if (!header || type == "session_meta")
            {
                if (type != "session_meta" || !Guid.TryParse(Text(payload, "id"), out var id))
                    throw new InvalidDataException();
                if (!header && chat.Parent is { } parent)
                {
                    session = Text(payload, "session_id");
                    var spawn = Field(Field(Field(payload, "source"), "subagent"), "thread_spawn");
                    var boundary = Field(payload, "subagent_history_start_ordinal");
                    if (id != chat.Id || id == parent || string.IsNullOrWhiteSpace(session) ||
                        Text(payload, "thread_source") != "subagent" || Text(payload, "history_mode") != "paginated" ||
                        Text(payload, "parent_thread_id") != parent.ToString("D") || Text(payload, "forked_from_id") != parent.ToString("D") ||
                        Text(spawn, "parent_thread_id") != parent.ToString("D") ||
                        Field(payload, "history_base").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
                        Field(payload, "forked_from_ordinal_exclusive").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
                        boundary.ValueKind != JsonValueKind.Number || !boundary.TryGetInt64(out inherited) || inherited < 2)
                        throw new InvalidDataException();
                }
                else if (chat.Parent != null
                    ? id != chat.Parent || ordinal >= inherited || Text(payload, "session_id") != session || Text(payload, "history_mode") != "paginated"
                    : id != chat.Id || Text(payload, "thread_source") == "subagent") throw new InvalidDataException();
                header = true;
                Normalize(Field(payload, "model_provider"));
            }
            else if (type == "event_msg" && Text(payload, "type") == "thread_settings_applied")
                Normalize(Field(Field(payload, "thread_settings"), "model_provider_id"));
            else if (type == "response_item") Clear(payload);
            else if (type == "compacted" && Field(payload, "replacement_history") is { ValueKind: JsonValueKind.Array } items)
            {
                // The envelope varies by service. Only a single final summary can be substituted.
                bool replace = false;
                foreach (var item in items.EnumerateArray())
                {
                    if (replace) throw new InvalidDataException();
                    replace = EncryptedSummary(item);
                    if (!replace) Clear(item, true);
                }
                if (replace)
                {
                    int last = items.GetArrayLength() - 1;
                    var meta = Field(payload, "replacement_history_metadata");
                    var messages = Field(Field(payload, "retained_context"), "assistant_messages");
                    if (meta.ValueKind != JsonValueKind.Array || meta.GetArrayLength() != last + 1 ||
                        meta[last].ValueKind != JsonValueKind.Object || messages.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException();
                    var complete = messages.EnumerateArray().Where(m => Field(m, "complete").ValueKind == JsonValueKind.True
                        && !string.IsNullOrWhiteSpace(Text(m, "text"))).ToArray();
                    if (complete.Length == 0) throw new InvalidDataException();
                    var answers = complete.Where(m => Text(m, "phase") == "final_answer").TakeLast(8).ToArray();
                    if (answers.Length == 0) answers = [complete[^1]];
                    var kept = meta[last].EnumerateObject().Where(p => p.Name is not
                        ("compaction_model_hash" or "compaction_without_file_error_sources")).ToDictionary(p => p.Name, p => p.Value);
                    Replace(meta[last], JsonSerializer.SerializeToUtf8Bytes(kept));
                    // Retain the original UTF-8 escaping of each complete answer.
                    int room = JsonMarshal.GetRawUtf8Value(items[last]).Length + edits.Sum(e => e.Length - e.Value.Length);
                    byte[] reply;
                    int first = 0;
                    do
                    {
                        var text = string.Join("\\n\\n", answers.Skip(first++).Select(a => Field(a, "text").GetRawText()[1..^1]));
                        reply = Encoding.UTF8.GetBytes(
                            $$$"""{"type":"message","role":"assistant","content":[{"type":"output_text","text":"{{{text}}}"}]}""");
                    } while (reply.Length > room && first < answers.Length);
                    if (reply.Length > room)
                    {
                        // Do not move a branch boundary or cut a UTF-8 character or JSON escape.
                        if (!portable) throw new InvalidDataException();
                        const string marker = " [节选]";
                        var retained = Text(answers[^1], "text")!;
                        var options = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                        int low = 0, high = Math.Min(room, retained.Length);
                        while (low < high)
                        {
                            int n = (low + high + 1) / 2;
                            int take = char.IsHighSurrogate(retained[n - 1]) ? n - 1 : n;
                            var candidate = JsonSerializer.SerializeToUtf8Bytes(new { type = "message", role = "assistant",
                                content = new[] { new { type = "output_text", text = retained[..take] + marker } } }, options);
                            if (candidate.Length > room) high = n - 1;
                            else { low = n; reply = candidate; }
                        }
                        if (low < 24 || reply.Length > room) throw new InvalidDataException();
                        excerpts++;
                    }
                    Replace(items[last], reply);
                    converted.Add(Text(items[last], "encrypted_content")!);
                    summaries++;
                }
            }
            ordinal++;
            if (edits.Count == 0) continue;
            foreach (var edit in edits.OrderBy(e => e.Start))
                patches.Add((offset + edit.Start, edit.Length, edit.Value));
            // Preserve every line boundary where possible. Only an unindexed,
            // legacy message with no spare bytes may need room for output_text.
            int extra = edits.Sum(e => e.Value.Length - e.Length);
            if (extra > 0)
            {
                int trim = Math.Min(extra, line.Length - line.Span.TrimEnd(" \t"u8).Length);
                if (trim > 0) patches.Add((end - trim, trim, []));
                growth += extra - trim;
            }
            else if (extra < 0) patches.Add((end, -extra, null));
        }
        if (!header || ordinal < inherited || portable && !standalone.IsSubsetOf(converted)) throw new InvalidDataException();
        // Partial conversion would strand the duplicate without its matching retained context.
        if (patches.Count == 0 || !portable && standalone.Overlaps(converted)) return (null, 0, 0, 0, pending, 0);
        if (growth > 0 && (fixedOffsets || HasOffsets(home, chat.Id))) throw new InvalidDataException();
        var changed = new byte[checked(source.Length + growth)];
        using var output = new MemoryStream(changed);
        int from = 0;
        foreach (var (at, length, value) in patches)
        {
            output.Write(source, from, at - from);
            if (value == null)
            {
                changed.AsSpan((int)output.Position, length).Fill((byte)' ');
                output.Position += length;
                from = at;
            }
            else
            {
                output.Write(value);
                from = at + length;
            }
        }
        output.Write(source.AsSpan(from));
        return (changed, summaries, attachments, excerpts, pending, formats);
    }

    static bool HasOffsets(string home, Guid thread)
    {
        var path = Path.Combine(Projects.Index(home), "thread_history_1.sqlite");
        if (!File.Exists(path)) return false;
        using var db = Projects.ReadOnly(path);
        db.Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            SELECT EXISTS(SELECT 1 FROM thread_turns WHERE thread_id=$id)
                OR EXISTS(SELECT 1 FROM thread_history_projection_state WHERE thread_id=$id)
                OR EXISTS(SELECT 1 FROM thread_items WHERE thread_id=$id)
            """;
        q.Parameters.AddWithValue("$id", thread.ToString("D"));
        return (long)q.ExecuteScalar()! != 0;
    }

    sealed record Chat(Guid Id, string Path, string Provider, Guid? Parent, bool Archived);

    // The first line records the previous index value. All remaining bytes are the original file.
    static void Backup(string data, Chat chat, byte[] before, bool keep)
    {
        var folder = Directory.CreateDirectory(Path.Combine(data, "history"));
        var tag = keep ? DateTime.UtcNow.Ticks.ToString() : "last";
        var path = Path.Combine(folder.FullName, $"{chat.Id:D}-{tag}.gz.dpapi");
        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            JsonSerializer.Serialize(zip, chat.Provider);
            zip.WriteByte((byte)'\n');
            zip.Write(before);
        }
        LocalFile.Replace(path, LocalFile.Read(path),
            ProtectedData.Protect(buffer.ToArray(), null, DataProtectionScope.CurrentUser));
    }

    static Dictionary<string, Chat> LocalThreads(string index, Account? owner, bool full)
    {
        using var db = Projects.ReadOnly(index);
        db.Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            WITH eligible AS (SELECT * FROM threads WHERE (archived=0 OR $full AND archived=1) AND model_provider<>''
                AND (creator_user_id IS NULL OR creator_user_id=$user)
                AND (creator_account_id IS NULL OR creator_account_id=$account)),
            users AS (SELECT * FROM eligible WHERE source IN ('vscode','cli','appServer')
                AND agent_role IS NULL AND attached_thread_parent_id IS NULL
                AND (thread_source IS NULL OR thread_source='user'))
            SELECT id, rollout_path, model_provider, NULL, archived FROM users
            UNION ALL
            SELECT t.id, t.rollout_path, t.model_provider, p.id, t.archived FROM eligible t
            JOIN thread_spawn_edges e ON e.child_thread_id=t.id JOIN users p ON e.parent_thread_id=p.id
            WHERE t.thread_source='subagent' AND (t.attached_thread_parent_id IS NULL OR t.attached_thread_parent_id=p.id)
            """;
        q.Parameters.AddWithValue("$full", full);
        q.Parameters.AddWithValue("$user", owner?.User ?? "");
        q.Parameters.AddWithValue("$account", owner?.Workspace ?? "");
        var paths = new Dictionary<string, Chat>(StringComparer.OrdinalIgnoreCase);
        using var rows = q.ExecuteReader();
        while (rows.Read())
        {
            var path = rows.GetString(1);
            var file = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
            Guid? parent = rows.IsDBNull(3) ? null : rows.GetGuid(3);
            if (Guid.TryParse(rows.GetString(0), out var id) && !paths.TryAdd(file, new(id, path, rows.GetString(2), parent, rows.GetBoolean(4))))
                paths[file] = new(Guid.Empty, path, "", null, false);
        }
        return paths;
    }

    static void Apply(string index, string file, Chat chat, byte[] before, byte[]? after)
    {
        if (chat.Provider == "openai")
        {
            LocalFile.Replace(file, before, after!);
            return;
        }
        // Resume consults the live thread row before it even opens the file.
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = index, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 1
        }.ConnectionString);
        db.Open();
        using var tx = db.BeginTransaction();
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            UPDATE threads SET model_provider='openai'
            WHERE id=$id AND rollout_path=$file AND model_provider=$old AND archived=$archived
            """;
        q.Parameters.AddWithValue("$id", chat.Id.ToString("D"));
        q.Parameters.AddWithValue("$file", chat.Path);
        q.Parameters.AddWithValue("$old", chat.Provider);
        q.Parameters.AddWithValue("$archived", chat.Archived);
        if (q.ExecuteNonQuery() != 1) throw new IOException();
        q.CommandText = "SELECT model_provider FROM threads WHERE id=$id AND rollout_path=$file AND archived=$archived";
        if (q.ExecuteScalar() as string != "openai") throw new IOException();
        if (after != null) LocalFile.Replace(file, before, after);
        else if (!LocalFile.Equal(before, LocalFile.Read(file))) throw new IOException();
        try { tx.Commit(); }
        catch
        {
            if (after != null) LocalFile.Replace(file, after, before);
            throw;
        }
    }

    public static string Prepare(string home, string data, Account? owner, Func<bool>? consent, bool portable = true, bool scan = false, bool full = false)
    {
        int updated = 0, summaries = 0, skipped = 0, busy = 0, providers = 0, unsupported = 0, attachments = 0, excerpts = 0, pending = 0, formats = 0;
        bool? approved = null;
        string note = "";
        try
        {
            var folders = (full ? new[] { "sessions", "archived_sessions" } : ["sessions"])
                .Select(name => Path.Combine(home, name)).Where(Directory.Exists).ToArray();
            if (folders.Length == 0) return "";
            if (folders.Any(p => File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))) throw new IOException();
            var index = Path.Combine(Projects.Index(home), "state_5.sqlite");
            var paths = LocalThreads(index, owner, full);
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false };
            foreach (var file in folders.SelectMany(dir => Directory.EnumerateFiles(dir, "*.jsonl", options)))
            {
                if (!paths.TryGetValue(file, out var chat)) continue;
                if (chat.Id == Guid.Empty) { unsupported++; continue; }
                try
                {
                    var before = File.ReadAllBytes(file);
                    var (after, count, opaque, partials, left, corrected) = Edit(before, chat, portable, home);
                    pending += left;
                    bool migrate = chat.Provider != "openai";
                    if (after == null && (!migrate || left > 0)) continue;
                    if (!scan)
                    {
                        if (count + opaque > 0 && !(approved ??= consent?.Invoke() ?? false)) { skipped++; continue; }
                        if (after != null) LocalFile.Check(file);
                        Backup(data, chat, before, count + opaque > 0 || migrate);
                        Apply(index, file, chat, before, after);
                    }
                    formats += corrected;
                    attachments += opaque;
                    excerpts += partials;
                    updated++;
                    if (migrate) providers++;
                    summaries += count;
                }
                catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException)
                { unsupported++; }
                catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33) { busy++; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or
                    CryptographicException or SqliteException) { skipped++; }
            }
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidCastException or InvalidOperationException or FormatException)
        { note = " 历史索引或目录暂不可读，续聊检查未完成。"; }
        if (busy > 0) note += $" {busy} 份聊天文件正被占用，可在程序退出后重试。";
        if (scan) return $" 待处理 {updated} 份聊天，含 {summaries} 条加密摘要（{excerpts} 条仅能节选）、{attachments} 条加密附加内容或推理项。未支持 {unsupported} 份，无法读取 {skipped} 份。待纠正 {formats} 条文本格式。" + note;
        if (pending > 0) note += $" 仍有 {pending} 条推理或加密附加内容，可能影响续聊。可用 --portable-history 重试。";
        if (updated > 0) note += $" 已备份并处理 {updated} 份聊天。";
        if (providers > 0) note += $" {providers} 份已切到 openai。";
        if (formats > 0) note += $" 已纠正 {formats} 条消息的文本格式。";
        if (summaries > 0) note += $" 已用留存答复替换 {summaries} 条摘要。";
        if (attachments > 0) note += $" 已处理 {attachments} 条服务专属的推理或加密附加内容。";
        if (excerpts > 0) note += $" {excerpts} 条答复仅能放入节选，完整原文仍在本机。";
        if (unsupported > 0) note += $" {unsupported} 份聊天格式异常、缺少完整答复或原行放不下，已保留原文件。";
        if (skipped > 0) note += $" {skipped} 份聊天未完成处理，跨服务续聊可能失败。";
        if (approved == false && consent == null) note += " 同意转换摘要、必要时节选并移除加密附加内容，可加 --portable-history 重试，部分上下文可能丢失。";
        return note;
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switcher;

// The v1 registry belongs to a single CODEX_HOME. Never scan orphaned
// snapshots, since the user may have deliberately removed their profiles.
sealed class Profiles(string home, string data, Connections apis)
{
    sealed record Login(Account Account, byte[] Original);
    internal record Relay(string Id, string Url, string? Catalog, byte[] Hash);
    sealed record Book(Dictionary<string, Login> Logins, string? Selected, Relay? Relay, int Apis, bool Complete);
    public record Result(int Apis, int Official, int Skipped)
    {
        public override string ToString() => $"旧版档案已导入   ·   官方账号 {Official} 个，API {Apis} 个" +
            (Skipped == 0 ? "。" : $"，{Skipped} 个未导入。请检查旧档案后重试。");
    }

    string FileName => Path.Combine(data, "profiles-v1.dpapi");
    byte[] Binding => Encoding.UTF8.GetBytes("profiles-v1\n" + home.ToUpperInvariant());
    Book Read(byte[]? source)
    {
        if (source == null) return new(new(), null, null, 0, false);
        var plain = ProtectedData.Unprotect(source, Binding, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<Book>(plain)!; }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    void Write(byte[]? before, Book book)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(book);
        try { LocalFile.Replace(FileName, before, ProtectedData.Protect(plain, Binding, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    static string? Field(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static string ApiKey(byte[] plain)
    {
        using var doc = JsonDocument.Parse(plain);
        var e = doc.RootElement;
        if (Field(e, "auth_mode") is not (null or "" or "apikey") ||
            e.TryGetProperty("tokens", out var tokens) && tokens.ValueKind != JsonValueKind.Null ||
            string.IsNullOrWhiteSpace(Field(e, "OPENAI_API_KEY"))) throw new InvalidDataException();
        return Field(e, "OPENAI_API_KEY")!;
    }

    internal static bool SameOwner(byte[]? bytes, Account? account)
    {
        if (account == null || bytes == null) return false;
        try { Official(bytes, "", DesktopState.Owner(account)!); return true; }
        catch (Exception e) when (e is InvalidDataException or JsonException or InvalidOperationException) { return false; }
    }

    // Read the same user/workspace identity used by v0.3. The native client
    // verifies the restored login. Claims alone do not establish authorization.
    static Account Official(byte[] plain, string name, string owner)
    {
        using var auth = JsonDocument.Parse(plain);
        var root = auth.RootElement;
        if (Field(root, "auth_mode") != "chatgpt" || !string.IsNullOrWhiteSpace(Field(root, "OPENAI_API_KEY")) ||
            !root.TryGetProperty("tokens", out var tokens) ||
            new[] { "id_token", "access_token", "refresh_token" }.Any(k => string.IsNullOrWhiteSpace(Field(tokens, k))))
            throw new InvalidDataException();
        foreach (var token in new[] { "id_token", "access_token" })
        {
            var parts = Field(tokens, token)!.Split('.');
            if (parts.Length != 3) continue;
            try
            {
                var value = parts[1].Replace('-', '+').Replace('_', '/');
                using var doc = JsonDocument.Parse(Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '=')));
                if (!doc.RootElement.TryGetProperty("https://api.openai.com/auth", out var claims)) continue;
                string? user = Field(claims, "chatgpt_user_id");
                string? workspace = Field(tokens, "account_id") ?? Field(claims, "chatgpt_account_id");
                if (!string.IsNullOrWhiteSpace(user) && !string.IsNullOrWhiteSpace(workspace) &&
                    DesktopState.Owner(user, workspace) == owner)
                    return new("", user, workspace, name, true) { Stored = true };
            }
            catch (Exception e) when (e is JsonException or FormatException) { }
        }
        throw new InvalidDataException();
    }

    public Result? Import(string root, bool report = false)
    {
        using var gate = File.Open(Path.Combine(data, "switch.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var before = LocalFile.Read(FileName);
        var book = Read(before);
        if (book.Complete) return report ? new(book.Apis, book.Logins.Count, 0) : null;
        string registry = Path.Combine(root, "profiles.json");
        if (!File.Exists(registry)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(registry));
        var index = doc.RootElement;
        if (index.GetProperty("version").GetInt32() != 1 || Field(index, "codex_home") is not { Length: > 0 } original ||
            !Path.IsPathFullyQualified(original)) throw new InvalidDataException();
        var sourceHome = Path.TrimEndingDirectorySeparator(Path.GetFullPath(original));
        if (!string.Equals(home, sourceHome, StringComparison.OrdinalIgnoreCase)) return null;
        if (File.Exists(Path.Combine(root, "transaction.dpapi"))) throw new IOException("请先在旧版完成上次切换。");
        var entropy = Encoding.UTF8.GetBytes("CodexProfileSwitcher/v1|" + sourceHome);
        int count = 0, failed = 0;
        var available = new HashSet<string>();
        var selected = Field(index, "active_official_profile_id");
        book = book with { Selected = null, Relay = null };
        var auth = LocalFile.Read(Path.Combine(home, "auth.json"));
        var text = new Settings(home).Read();
        string? key = null;
        try
        {
            if (auth != null && text != null && !apis.Away && Settings.Active(text) == null) key = ApiKey(auth);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException) { }
        try
        {
            foreach (var kind in new[] { "official", "api" })
            foreach (var row in index.GetProperty(kind + "_profiles").EnumerateArray())
            {
                try
                {
                    string file = Field(row, "auth_file") ?? "";
                    if (!Regex.IsMatch(file, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,120}\.auth\.dpapi\z") ||
                        Field(row, "name") is not { Length: > 0 } name || Field(row, "id") is not { Length: > 0 } id)
                        throw new InvalidDataException();
                    var path = Path.Combine(root, "profiles", file);
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
                    var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), entropy, DataProtectionScope.CurrentUser);
                    try
                    {
                        if (kind == "official")
                        {
                            var owner = Field(row, "owner") ?? "";
                            var account = Official(plain, name, owner);
                            if (available.Add(owner)) book.Logins.TryAdd(owner, new(account, plain.ToArray()));
                            if (id == selected) book = book with { Selected = owner };
                        }
                        else
                        {
                            string token = ApiKey(plain);
                            var api = apis.Import(name, Field(row, "base_url") ?? "", token);
                            count++;
                            if (key == token && id == Field(index, "active_api_profile_id"))
                            {
                                var source = Field(row, "model_catalog_source_official_id") ?? "";
                                var catalog = Field(row, "model_catalog_mode") == "official" && Regex.IsMatch(source, @"\Aofficial-[a-f0-9]{64}\z")
                                    ? Path.Combine(root, "model-catalogs", source + ".json")
                                    : Field(row, "model_catalog_json") is { Length: > 0 } custom ? custom : Path.Combine(root, "relay-models.json");
                                try
                                {
                                    Settings.Detach(text!, api.Url, catalog);
                                    book = book with { Relay = new(api.Id, api.Url, catalog, SHA256.HashData(auth!)) };
                                }
                                catch (InvalidDataException) { /* An unrelated endpoint stays unmanaged. */ }
                            }
                        }
                    }
                    finally { CryptographicOperations.ZeroMemory(plain); }
                }
                catch (Exception e) when (e is IOException or CryptographicException or ArgumentException or
                    InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException) { failed++; }
            }
            // A partially imported registry must not turn a known return account into a blank login.
            if (book.Relay != null && !string.IsNullOrWhiteSpace(selected) && book.Selected == null)
            {
                book = book with { Relay = null };
                if (failed == 0) failed++;
            }
            book = book with { Apis = count, Complete = failed == 0 };
            Write(before, book);
            return new(count, available.Count, failed);
        }
        finally
        {
            if (auth != null) CryptographicOperations.ZeroMemory(auth);
            foreach (var login in book.Logins.Values) CryptographicOperations.ZeroMemory(login.Original);
        }
    }

    public Account[] Merge(Account[] native)
    {
        var result = native.ToList();
        foreach (var (owner, login) in Read(LocalFile.Read(FileName)).Logins)
        {
            int i = result.FindIndex(a => DesktopState.Owner(a) == owner);
            if (i < 0) result.Add(login.Account with { Current = false });
            else result[i] = result[i] with { Name = login.Account.Name };
        }
        return result.ToArray();
    }

    public (Relay? Source, ReturnLogin? Back) Recognize(string? text)
    {
        if (text == null || !text.Contains("openai_base_url") || Settings.Active(text) != null) return default;
        var book = Read(LocalFile.Read(FileName));
        if (book.Relay is not { } relay) return default;
        var bytes = LocalFile.Read(Path.Combine(home, "auth.json"));
        try
        {
            if (bytes == null ? !apis.Away : !SHA256.HashData(bytes).AsSpan().SequenceEqual(relay.Hash)) return default;
            try { Settings.Detach(text, relay.Url, relay.Catalog); }
            catch (InvalidDataException) { return default; }
            var prior = book.Logins.GetValueOrDefault(book.Selected ?? "");
            return (relay, new(prior?.Original, prior == null ? [] : [prior.Account], relay.Hash));
        }
        finally { if (bytes != null) CryptographicOperations.ZeroMemory(bytes); }
    }

    public byte[] Restore(Account target)
    {
        var book = Read(LocalFile.Read(FileName));
        return book.Logins[DesktopState.Owner(target)!].Original;
    }

    // Keep the most recent native login when moving to a different local slot.
    public void Remember(ReturnLogin back)
    {
        if (back.Accounts.SingleOrDefault(a => a.Current) is not { } current || back.Original == null) return;
        var source = LocalFile.Read(FileName);
        var book = Read(source);
        var owner = DesktopState.Owner(current)!;
        var name = book.Logins.GetValueOrDefault(owner)?.Account.Name ?? current.Name;
        book.Logins[owner] = new(current with { Name = name, Stored = true }, back.Original);
        Write(source, book);
    }
}

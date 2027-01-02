using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Switcher;

record Api(string Id, string Name, string Url, byte[] Secret)
{
    public override string ToString() => $"{Name}   ·   {Url}";

    byte[] Binding(string home) => Encoding.UTF8.GetBytes($"{home.ToUpperInvariant()}\n{Id}\n{Url}");
    public byte[] Open(string home) =>
        ProtectedData.Unprotect(Secret, Binding(home), DataProtectionScope.CurrentUser);

    public static Api Create(string home, string name, string url, string key)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
            throw new ArgumentException("请填写完整的 HTTPS 服务地址，调试时可使用本机回环地址。");
        if (string.IsNullOrWhiteSpace(name) || key.Length == 0 || key.Any(c => c < 33 || c > 126))
            throw new ArgumentException("请填写连接名称和有效的 API 密钥。");
        var api = new Api(Guid.NewGuid().ToString("N"), name.Trim(), uri.AbsoluteUri.TrimEnd('/'), []);
        // Native file login format, validated by a fresh Codex process on activation.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { auth_mode = "apikey", OPENAI_API_KEY = key });
        try { return api with { Secret = ProtectedData.Protect(bytes, api.Binding(home), DataProtectionScope.CurrentUser) }; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}

// Codex replaces the entire saved-login record on API sign-in. Keep one opaque return copy.
sealed record ReturnLogin(byte[]? Original, Account[] Accounts, byte[] ApiHash)
{
    public bool Owns(byte[]? login) => login == null || SHA256.HashData(login).AsSpan().SequenceEqual(ApiHash);
}

class Connections(string home, string folder)
{
    readonly string saved = Path.Combine(folder, "official.dpapi");
    readonly byte[] entropy = Encoding.UTF8.GetBytes("official\n" + home.ToUpperInvariant());
    public bool Away => File.Exists(saved);
    public byte[]? Saved => LocalFile.Read(saved);

    public ReturnLogin Unseal(byte[] encrypted)
    {
        var bytes = ProtectedData.Unprotect(encrypted, entropy, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<ReturnLogin>(bytes)!; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public byte[] Seal(ReturnLogin record)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record);
        try { return ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save(byte[]? expected, byte[]? next) => LocalFile.Replace(saved, expected, next);
    string PathFor(string id) => Path.Combine(folder, Guid.ParseExact(id, "N").ToString("N") + ".dpapi");

    public IEnumerable<Api> List()
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*.dpapi"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) continue;
            Api api;
            try { api = Read(Path.GetFileNameWithoutExtension(file)); }
            catch (Exception e) when (e is IOException or InvalidDataException or FormatException or JsonException)
            { continue; }
            yield return api;
        }
    }

    public Api Read(string id) => JsonSerializer.Deserialize<Api>(File.ReadAllBytes(PathFor(id))) is { } api && api.Id == id
        ? api : throw new InvalidDataException("连接档案不完整。");

    public Api Import(string name, string url, string key)
    {
        var api = Api.Create(home, name, url, key);
        foreach (var other in List().Where(i => i.Url == api.Url))
        {
            try
            {
                var plain = other.Open(home);
                try { if (Profiles.ApiKey(plain) == key) return other; }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            catch (Exception e) when (e is CryptographicException or JsonException or InvalidDataException) { }
        }
        LocalFile.Replace(PathFor(api.Id), null, JsonSerializer.SerializeToUtf8Bytes(api));
        return api;
    }

    public Api Add(string name, string url, string key)
    {
        var api = Api.Create(home, name, url, key);
        LocalFile.Replace(PathFor(api.Id), null, JsonSerializer.SerializeToUtf8Bytes(api));
        return api;
    }
}

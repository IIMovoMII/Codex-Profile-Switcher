using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Switcher;

sealed partial class Switch
{
    // One pending handoff, plus one undo point for a service that fails on first use.
    string Pending => Path.Combine(data, "switch-pending.dpapi");
    string Previous => Path.Combine(data, "switch-previous.dpapi");
    public bool Interrupted => File.Exists(Pending);
    public bool CanReturn => Interrupted || File.Exists(Previous);
    byte[] Scope => Encoding.UTF8.GetBytes("switch-v1\n" + home.ToUpperInvariant());

    sealed record Connection(string? Before, byte[]? Login, byte[]? Saved, string? After,
        byte[]? LoginHash, byte[]? SavedHash, Account? Destination, Account? NativeSource);

    static byte[]? Hash(byte[]? value) => value == null ? null : SHA256.HashData(value);

    void Stage(string? before, byte[]? login, byte[]? saved, string? after, byte[]? next,
        byte[]? interim, Account? destination, Account? nativeSource = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Connection(before, login, saved, after,
            Hash(next), Hash(interim), destination, nativeSource));
        try { LocalFile.Replace(Pending, null, ProtectedData.Protect(bytes, Scope, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    Connection ReadConnection(string path)
    {
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Scope, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<Connection>(bytes) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    void Finish(bool changed)
    {
        if (changed) File.Move(Pending, Previous, true);
        else File.Delete(Pending);
    }

    static IOException Changed() => new("登录或服务地址已在助手外更改。已保留当前连接和恢复记录。");

    void RestoreConnection(Connection prior, bool interrupted)
    {
        string? text = config.Read();
        var login = LocalFile.Read(auth);
        var saved = Apis.Saved;
        var restore = text == prior.Before ? text : text == prior.After ? prior.Before :
            Settings.Revert(text, prior.After, prior.Before);
        bool original = LocalFile.Equal(login, prior.Login);
        if (!original && !(interrupted && login == null) && !LocalFile.Equal(Hash(login), prior.LoginHash) &&
            !Profiles.SameOwner(login, prior.Destination)) throw Changed();
        if (!LocalFile.Equal(saved, prior.Saved) && !LocalFile.Equal(Hash(saved), prior.SavedHash) &&
            !(saved == null && Settings.Active(prior.After) == null)) throw Changed();

        if (prior.NativeSource is { } source && original && prior.Destination != null)
        {
            // Native multi-account sessions can also be held outside auth.json.
            using var service = Service();
            var active = service.Accounts().SingleOrDefault(a => a.Current);
            if (DesktopState.Owner(active) != DesktopState.Owner(source))
            {
                if (DesktopState.Owner(active) != DesktopState.Owner(prior.Destination)) throw Changed();
                service.Select(source);
            }
            service.Verify(null, owner: source);
        }

        if (!original || text != restore)
        {
            if (text != restore) config.CheckWritable();
            if (login != null) LocalFile.Check(auth);
        }
        if (!interrupted) File.Move(Previous, Pending);
        if (!original && login != null) LocalFile.Replace(auth, login, null);
        if (text != restore) config.Replace(text, restore);
        if (config.Read() != restore) throw Changed();
        if (!original && prior.Login != null) LocalFile.Replace(auth, null, prior.Login);
        if (!LocalFile.Equal(saved, prior.Saved)) Apis.Save(saved, prior.Saved);
        if (!LocalFile.Equal(LocalFile.Read(auth), prior.Login) && prior.NativeSource == null ||
            !LocalFile.Equal(Apis.Saved, prior.Saved) || config.Read() != restore) throw Changed();
        File.Delete(Pending);
    }

    public string Recover()
    {
        using var gate = File.Open(Path.Combine(data, "switch.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (!CanReturn) throw new IOException("没有可恢复的上个连接。");
        bool interrupted = Interrupted;
        var prior = ReadConnection(interrupted ? Pending : Previous);
        using var maintenance = Maintenance.Begin(appId == null ? data :
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (appId != null) CloseDesktop();
        try { RestoreConnection(prior, interrupted); }
        catch
        {
            if (!Interrupted) OpenDesktop();
            throw;
        }
        return "已恢复上个连接。" + OpenDesktop();
    }
}

using System.Diagnostics;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Switcher.Infrastructure.Tests")]
[assembly: InternalsVisibleTo("Switcher.UpgradeProbe")]

namespace Switcher.Infrastructure.Updates;

internal static class InstallerStart
{
    internal static ProcessStartInfo Create(string installer, string applicationDirectory)
    {
        var start = new ProcessStartInfo(installer) { UseShellExecute = true };
        var app = Normalize(applicationDirectory);
        var marker = Path.Combine(app, "switcher-launcher-dir.txt");
        if (!File.Exists(marker))
        {
            // Portable/source builds are not the destination of a new installation.
            if (!Directory.EnumerateFiles(app, "unins*.dat").Any()) return start;
            throw InvalidLocation();
        }

        var launcher = ReadDirectory(marker);
        if (!File.Exists(Path.Combine(launcher, "CodexProfileSwitcher.vbs")) ||
            !string.Equals(ReadDirectory(Path.Combine(launcher, "install-path.txt")), app, StringComparison.OrdinalIgnoreCase))
            throw InvalidLocation();

        start.ArgumentList.Add("/DIR=" + app);
        start.ArgumentList.Add("/SWITCHERLAUNCHERDIR=" + launcher);
        return start;
    }

    private static string ReadDirectory(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 65536) throw InvalidLocation();
        return Normalize(File.ReadAllText(path).TrimEnd('\r', '\n'));
    }

    private static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw InvalidLocation();
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static InvalidDataException InvalidLocation() =>
        new("固定入口与当前安装目录不匹配，已停止更新。请检查入口目录和 install-path.txt。");
}

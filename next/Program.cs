using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;

namespace Switcher;

static class Program
{
    // Resolve the packaged CLI and its matching protocol handler together.
    static (string Cli, string App) Desktop()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("""
            $ErrorActionPreference='Stop'
            [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
            $pkg = Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1
            $entry = (Get-AppxPackageManifest -Package $pkg.PackageFullName).Package.Applications.Application |
                Where-Object { $_.SelectSingleNode('.//*[local-name()="Protocol" and @Name="codex"]') }
            if (@($entry).Count -ne 1) { exit 1 }
            Join-Path $pkg.InstallLocation 'app\resources\codex.exe'
            $pkg.PackageFamilyName + '!' + $entry.Id
            """);
        using var proc = Process.Start(info)!;
        var cli = proc.StandardOutput.ReadLine();
        var id = proc.StandardOutput.ReadLine();
        proc.WaitForExit();
        if (proc.ExitCode != 0 || cli == null || !File.Exists(cli) || string.IsNullOrEmpty(id))
            throw new IOException("未找到 Codex 桌面版或随附的命令行程序，请先安装并打开 Codex。");
        return (cli, id);
    }

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            var (cli, appId) = Desktop();
            if (args is ["check"] or ["demo"]) return Sample.Run(cli, args[0] == "check");
            string home = Environment.GetEnvironmentVariable("CODEX_HOME") ?? "";
            if (home == "") home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
            if (!Directory.Exists(home)) throw new IOException("请先运行 Codex，再通过切换助手入口启动。");
            string data = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexProfileSwitcher", "services",
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(home.ToUpperInvariant()))));
            Directory.CreateDirectory(data);
            var app = new Switch(home, data, cli, appId);
            if (args.Length == 0 || args is ["import"] or ["list"] or ["use", ..])
            {
                var root = Path.GetDirectoryName(Path.GetDirectoryName(data))!;
                try
                {
                    var result = app.Profiles.Import(root, args is ["import"]);
                    app.ImportNotice = result?.ToString() ?? "";
                    if (args is ["import"])
                    {
                        Console.WriteLine(result == null ? "此工作区没有旧版档案。" : app.ImportNotice);
                        return result?.Skipped > 0 ? 1 : 0;
                    }
                }
                catch
                {
                    app.ImportNotice = "旧档案导入未完成，请检查工作区、文件占用和旧版切换状态后重试。";
                    if (args is ["import"]) { Console.Error.WriteLine(app.ImportNotice); return 1; }
                }
            }
            return Dispatch(app, args);
        }
        catch (Exception e)
        {
            if (args is ["check"]) Console.Error.WriteLine(e);
            else
            {
                string message = e is IOException or InvalidDataException or ArgumentException ? e.Message : "请核对 Codex 版本、连接档案和工作区。";
                if (args.Length == 0 || args is ["demo"]) MessageBox.Show(message, "Codex 账号切换");
                else Console.Error.WriteLine(message);
            }
            return 1;
        }
    }

    internal static int Dispatch(Switch app, string[] args)
    {
        bool portable = args.LastOrDefault() != "--convert-compactions";
        bool approved = args.LastOrDefault() is "--convert-compactions" or "--portable-history";
        Func<bool>? consent = approved ? () => true : null;
        switch (args)
        {
            case ["recover"]:
                Console.WriteLine(app.Recover());
                break;
            case ["list"]:
                Console.WriteLine("模型服务   " + app.Description());
                foreach (var api in app.Apis.List()) Console.WriteLine($"{api.Id}   {api}");
                break;
            case ["use", var id, ..] when args.Length == 2 || args.Length == 3 && approved:
                var target = id == "official" ? null : app.Apis.Read(id);
                Console.WriteLine(app.Use(target, confirmCompactions: consent, portable: portable));
                break;
            case ["desktop-scan"] or ["desktop-repair"]:
                Console.WriteLine(app.Repair(scope: "desktop", scan: args[0] == "desktop-scan"));
                break;
            case ["project-scan" or "project-repair", "--infer-from-cwd" or "--trust-desktop"]:
                Console.WriteLine(app.Repair(scope: "projects", scan: args[0] == "project-scan",
                    infer: args[1] == "--infer-from-cwd", trust: args[1] == "--trust-desktop"));
                break;
            case ["history-scan", "--full-history"]:
                Console.WriteLine(app.Repair(scope: "history", scan: true, full: true));
                break;
            case ["history-repair", "--full-history", ..] when args.Length == 2 || args.Length == 3 && approved:
                Console.WriteLine(app.Repair(consent, "history", portable: portable, full: true));
                break;
            case ["inspect"] or ["history-scan"] or ["project-scan"]:
                Console.WriteLine(app.Repair(scope: args[0] switch { "project-scan" => "projects", "history-scan" => "history", _ => "all" }, scan: true));
                break;
            case ["repair" or "history-repair" or "history-prepare", ..] when args.Length == 1 || args.Length == 2 && approved:
            case ["project-repair"]:
                Console.WriteLine(app.Repair(consent, args[0] switch { "project-repair" => "projects", "repair" => "all", _ => "history" }, portable: portable, full: args[0] == "history-prepare"));
                break;
            case []: new Application().Run(new MainWindow(app)); break;
            default: Console.Error.WriteLine("支持 import、list、recover、use official、use <连接 ID>、inspect、repair、history-scan、history-repair、project-scan、project-repair、desktop-scan、desktop-repair、check 和 demo。项目检查和修复可加 --trust-desktop 或 --infer-from-cwd，历史检查和修复可加 --full-history。use 或修复历史可追加 --convert-compactions 或 --portable-history。"); return 2;
        }
        return 0;
    }
}

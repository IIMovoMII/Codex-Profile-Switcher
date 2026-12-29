using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Switcher.Core.Paths;
using Switcher.Desktop;
using Switcher.Infrastructure;
using Switcher.Infrastructure.Updates;

// Invoked by test-installer.ps1 only. The feed serves the current isolated build locally.
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var (setup, root, id, expectedHash) = (args[0], args[1], args[2], args[3]);
        if (!Guid.TryParseExact(id, "N", out _) ||
            !Path.GetFullPath(root).StartsWith(Path.Combine(Path.GetTempPath(), "CodexSwitcherInstallTest-"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid test installation.");
        var install = Path.Combine(root, "installed application 中文");
        var launcher = Path.Combine(root, "fixed launcher 中文");
        var home = Path.Combine(root, "codex home");
        var data = Path.Combine(root, "switcher data");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/CodexProfileSwitcher;component/Themes/Light.xaml", UriKind.Relative) });
        Environment.SetEnvironmentVariable("CODEX_SWITCHER_DISABLE_UPDATE_CHECK", "1");
        using var client = new HttpClient(new LocalFeed(setup));
        Process? installer = null;
        var updates = new GitHubUpdateService(client, "0.0.1")
        {
            ApplicationDirectory = install,
            StartInstaller = start =>
            {
                using var file = File.OpenRead(start.FileName);
                if (!Convert.ToHexString(SHA256.HashData(file)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase) ||
                    !start.ArgumentList.SequenceEqual(new[] { "/DIR=" + install, "/SWITCHERLAUNCHERDIR=" + launcher }))
                    throw new InvalidDataException("Unexpected package or upgrade destinations.");
                foreach (var option in new[] { "/SWITCHERTESTID=" + id, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/TASKS=desktopicon" })
                    start.ArgumentList.Add(option);
                start.WindowStyle = ProcessWindowStyle.Hidden;
                installer = Process.Start(start) ?? throw new IOException("Installer could not start.");
                return Process.GetProcessById(installer.Id);
            }
        };
        var host = ApplicationHost.Create(new SwitcherPaths(home, data), Path.Combine(root, "mock-codex-must-not-be-called.exe"));
        var window = new MainWindow(host, updates) { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
        var model = (MainViewModel)window.DataContext;
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var confirmations = new List<string>();
        model.Confirm = (_, title) => { confirmations.Add(title); return true; };
        window.ContentRendered += async (_, _) =>
        {
            try
            {
                model.ShowUpdatesCommand.Execute(null);
                await model.CheckUpdatesCommand.ExecuteAsync(null);
                if (!model.HasNewVersion) throw new Exception(model.UpdateStatus);
                await Click(window, "下载更新", model.DownloadUpdateCommand);
                if (!model.CanInstall) throw new Exception(model.OperationStatus);
                await Click(window, "安装更新", model.InstallUpdateCommand);
                if (!closed || installer is null || !confirmations.SequenceEqual(new[] { "下载更新", "安装更新" }))
                    throw new Exception("Upgrade did not close the main window: " + model.OperationStatus);
                await installer.WaitForExitAsync();
                app.Shutdown(installer.ExitCode);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        try { return app.Run(window); }
        finally { installer?.Dispose(); }
    }

    private static async Task Click(Window window, string label, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        window.UpdateLayout();
        var button = Descendants(window).OfType<Button>().Single(b => b.Content as string == label && b.IsVisible);
        if (!button.IsEnabled || button.Command != command) throw new Exception("Unexpected button: " + label);
        await command.ExecuteAsync(button.CommandParameter);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class LocalFeed(string setup) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            const string releases = "https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/";
            var name = Path.GetFileName(setup);
            var tag = "v" + Path.GetFileNameWithoutExtension(name).Split('-').Last();
            var download = releases + "download/" + tag + "/";
            var path = request.RequestUri!.AbsolutePath;
            HttpContent body = path.EndsWith("/latest")
                ? new StringContent(JsonSerializer.Serialize(new { tag_name = tag, html_url = releases + "tag/" + tag,
                    assets = new[] { name, name + ".sha256" }.Select(n => new { name = n, browser_download_url = download + n }) }))
                : new ByteArrayContent(File.ReadAllBytes(path.EndsWith(".sha256") ? setup + ".sha256" : setup));
            return Task.FromResult(new HttpResponseMessage { RequestMessage = request, Content = body });
        }
    }
}

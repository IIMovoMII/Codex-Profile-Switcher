using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Switcher;

public partial class MainWindow : Window
{
    readonly Switch app;

    internal MainWindow(Switch app)
    {
        InitializeComponent();
        this.app = app;
        AutoHistory.IsChecked = app.AutoHistory;
        Mode.Text = app.Demo ? "    ·    隔离演示" : "";
        StateChanged += (_, _) =>
        {
            bool full = WindowState == WindowState.Maximized;
            Zoom.Content = full ? "\uE923" : "\uE922";
            Zoom.ToolTip = full ? "还原" : "最大化";
            ((Grid)Content).Margin = full ? new Thickness(7) : new Thickness(0);
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Editor.IsVisible) Cancel(this, e); };
        AccountsTab.IsChecked = true;
        Loaded += Refresh;
        Closing += (_, e) => e.Cancel = !Actions.IsEnabled;
    }

    void Refract(object sender, MouseEventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var surface = (Grid)sender;
        var cursor = e.GetPosition(surface);
        double x = cursor.X / surface.ActualWidth, y = cursor.Y / surface.ActualHeight;
        Reflection.Center = Reflection.GradientOrigin = new(x, y);
        Float.X = (x - .5) * 8;
        Float.Y = (y - .5) * 5;
    }

    void ResetGlass(object sender, MouseEventArgs e)
    {
        Reflection.Center = Reflection.GradientOrigin = new(.23, .06);
        Float.X = Float.Y = 0;
    }

    void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void Maximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    void ExitWindow(object sender, RoutedEventArgs e) => Close();
    void Dismiss(object sender, RoutedEventArgs e) => Message("");
    void Message(string text)
    {
        Status.Text = text.Trim();
        Notice.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    void ShowPage(ScrollViewer page)
    {
        foreach (var panel in new[] { Home, Tools, Editor })
            panel.Visibility = panel == page ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = page == Home ? Visibility.Visible : Visibility.Collapsed;
        if (SystemParameters.ClientAreaAnimation) page.BeginAnimation(OpacityProperty,
            new DoubleAnimation(.45, 1, TimeSpan.FromMilliseconds(170)) { FillBehavior = FillBehavior.Stop });
    }

    void Navigate(object sender, RoutedEventArgs args)
    {
        var page = sender == ToolsTab ? Tools : Home;
        Secret.Clear();
        ShowPage(page);
    }

    void Edit(object sender, RoutedEventArgs args)
    {
        Message("");
        ShowPage(Editor);
        Nav.IsEnabled = false;
        Editor.ScrollToTop();
        Alias.Focus();
    }

    void Cancel(object sender, RoutedEventArgs args)
    {
        Alias.Clear(); Address.Clear(); Secret.Clear();
        Message("");
        Nav.IsEnabled = true;
        ShowPage(Home);
        NewApi.Focus();
    }

    void AddressChanged(object sender, TextChangedEventArgs e) =>
        Example.Visibility = Address.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

    void Save(object sender, RoutedEventArgs args)
    {
        try
        {
            if (app.Demo) { Message("隔离演示不会保存密钥。"); return; }
            app.Apis.Add(Alias.Text, Address.Text, Secret.Password);
            Cancel(sender, args);
            Run(() => "API 连接已保存在本机，当前连接未变。");
        }
        catch (ArgumentException e) { Message(e.Message); }
        catch { Message("保存失败，请检查本机数据目录。"); }
        finally { Secret.Clear(); }
    }

    void Refresh(object sender, RoutedEventArgs args) => Run(null);

    void ReturnPrevious(object sender, RoutedEventArgs args) => Run(app.Recover);
    void Inspect(object sender, RoutedEventArgs args) => Run(() => app.Repair(scan: true));
    void Repair(object sender, RoutedEventArgs args) => Run(() => app.Repair(() => ConfirmCompactions(false)));

    void SetHistory(object sender, RoutedEventArgs args)
    {
        try { app.AutoHistory = AutoHistory.IsChecked == true; Message(""); }
        catch { AutoHistory.IsChecked = app.AutoHistory; Message("无法保存偏好，请检查本机数据目录。"); }
    }

    bool AllowHistory()
    {
        if (app.AutoHistory) return true;
        if (!ConfirmCompactions(true)) return false;
        try
        {
            app.AutoHistory = true;
            Dispatcher.Invoke(() => AutoHistory.IsChecked = true);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Dispatcher.Invoke(() => MessageBox.Show(this, "无法保存偏好，仅本次处理。", "跨服务续聊"));
        }
        return true;
    }

    bool ConfirmCompactions(bool remember) => Dispatcher.Invoke(() => MessageBox.Show(this,
        (remember ? "允许当前工作区在本次及以后的切换中自动适配加密记录吗？可在「维护」中关闭。" : "允许本次修复适配加密记录吗？") +
        "\n\n助手会先备份，再用至多八条留存答复或节选替换加密摘要，跳过旧推理和重复摘要，移除可选加密字段。" +
        "\n\n可见正文保留，模型可能丢失早期上下文。选「否」跳过相关聊天。",
        "跨服务续聊", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);

    async void Run(Func<string>? change)
    {
        if (!Actions.IsEnabled) return;
        Actions.IsEnabled = Nav.IsEnabled = false;
        Message(change == null ? "" : "正在处理，请稍候…");
        string result = app.ImportNotice;
        app.ImportNotice = "";
        try
        {
            if (change != null)
                try { result = await Task.Run(change); }
                catch (Exception e) { result = e.Message; }
            ReturnButton.Visibility = app.CanReturn ? Visibility.Visible : Visibility.Collapsed;
            if (app.Interrupted)
            {
                Choices.Children.Clear(); Count.Text = "";
                Current.Text = "上次切换未完成";
                Detail.Text = "已保留上个连接的恢复记录";
                Message(result);
                return;
            }
            var (id, description, apis) = await Task.Run(() => (app.Active, app.Description(), app.Apis.List().ToArray()));
            Account[] accounts;
            try { accounts = await Task.Run(app.Accounts); }
            catch
            {
                accounts = app.Profiles.Merge([]);
                result += " 未能读取 Codex 当前账号，已显示本机档案。";
            }
            var owner = accounts.SingleOrDefault(a => a.Current);
            var active = apis.FirstOrDefault(a => a.Id == id && a.ToString() == description);
            Current.Text = active?.Name ?? (id != null ? "连接待核对" : owner?.Name ?? "未识别官方登录");
            Dot.Fill = ColorOf(active == null ? "Blue" : "Lilac");
            Current.ToolTip = Current.Text;
            Detail.Text = active != null ? "API   ·   " + active.Url :
                id == null && owner != null ? "官方账号   ·   " + description : description;
            Detail.ToolTip = Detail.Text;
            Choices.Children.Clear();
            Count.Text = $"{accounts.Length + apis.Length} 个";
            if (owner == null)
                Row(Choices, "官方账号", id == null ? "在 Codex 中登录" : "恢复原登录", "\uE77B",
                    id == null ? "去登录" : "返回官方", () => Run(() => app.Use(null, null, AllowHistory)));
            foreach (var a in accounts.OrderByDescending(a => a.Current))
            {
                bool here = id == null && a.Current;
                string label = here ? "重新应用" : a.Current ? "返回官方" : "切换";
                Row(Choices, a.Name, a.Stored ? "官方账号   ·   本机已保存" : "官方账号   ·   ChatGPT", "\uE77B",
                    label, () => Run(() => app.Use(null, a, AllowHistory)), here);
            }
            foreach (var api in apis.OrderByDescending(a => a == active).ThenBy(a => a.Name))
                Row(Choices, api.Name, "API   ·   " + api.Url, "\uE943", api == active ? "重新应用" : "切换",
                    () => Run(() => app.Use(api, null, AllowHistory)), api == active);
            Message(result);
        }
        catch
        {
            Choices.Children.Clear(); Count.Text = Detail.Text = "";
            Current.Text = "连接待核对";
            Message(result + " 读取失败，请检查配置和连接档案，然后刷新。"); return;
        }
        finally { Actions.IsEnabled = Nav.IsEnabled = true; }
    }

    Brush ColorOf(string key) => (Brush)FindResource(key);
    void Row(StackPanel list, string name, string detail, string glyph, string action, Action click, bool selected = false)
    {
        if (list.Children.Count > 0) list.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(28,78,88,141)) });
        var line = new DockPanel { Margin = new(1,15,1,15) };
        bool api = glyph == "\uE943";
        line.Children.Add(new Border
        {
            Width = 44, Height = 44, CornerRadius = new(15), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(api ? Color.FromRgb(236,229,255) : Color.FromRgb(220,233,255)),
            Child = new TextBlock { Text = glyph, Foreground = ColorOf(api ? "Lilac" : "Blue"), FontSize = 21,
                FontFamily = new FontFamily("Segoe MDL2 Assets"), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center }
        });
        var button = new Button { Content = action, MinWidth = 82, VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(selected ? Color.FromArgb(0,0,0,0) : Color.FromRgb(223,234,255)),
            BorderBrush = Brushes.Transparent, Foreground = ColorOf(selected ? "Subtle" : "Blue") };
        System.Windows.Automation.AutomationProperties.SetName(button, action + " " + name);
        button.Click += (_, _) => click();
        DockPanel.SetDock(button, Dock.Right);
        line.Children.Add(button);
        if (selected)
        {
            var badge = new TextBlock { Text = "✓  使用中", Foreground = ColorOf("Blue"), FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new(0,0,7,0), FontSize = 13 };
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
        }
        var text = new StackPanel { Margin = new(14,0,10,0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, ToolTip = name, FontWeight = FontWeights.SemiBold, FontSize = 16,
            TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = detail, ToolTip = detail, Foreground = ColorOf("Subtle"), FontSize = 13,
            Margin = new(0,4,0,0), TextTrimming = TextTrimming.CharacterEllipsis });
        line.Children.Add(text);
        list.Children.Add(line);
    }
}

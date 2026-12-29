using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using Switcher.Infrastructure;
namespace Switcher.Desktop;
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    public MainWindow(ApplicationHost host, Switcher.Core.Updates.IUpdateService? updates = null)
    {
        InitializeComponent(); DataContext = _viewModel = new MainViewModel(host, updates);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _viewModel.InstallerStarted += Close;
        _viewModel.SelectFallbackLocations = resolution =>
        {
            var dialog = new Views.LocationRecoveryWindow(new Infrastructure.Configuration.DataLocationResolver(), resolution) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                _viewModel.LocationMessage = "已验证并记住新位置，请关闭并重新打开切换器后使用。现有窗口的路径保持不变。";
                _viewModel.HasUnavailableLocations = !new Infrastructure.Configuration.DataLocationResolver().Verify(host.Paths).IsValid;
            }
        };
    }
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (MaterialEnabled) ConfigureSidebarMaterial();
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(AdjustMaximizedBounds);
    }

    public bool MaterialEnabled { get; } = CanUseMaterial();

    private static bool CanUseMaterial()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || SystemParameters.HighContrast ||
            SystemParameters.IsRemoteSession || System.Windows.Media.RenderCapability.Tier < 0x10000)
            return false;
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1) is 1;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return false;
        }
    }

    private void ConfigureSidebarMaterial()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget is not { } target) return;
        const int systemBackdropType = 38;
        const int cornerPreference = 33;
        int acrylic = 3, rounded = 2;
        if (DwmSetWindowAttribute(hwnd, systemBackdropType, ref acrylic, sizeof(int)) != 0) return;
        // Let WindowChrome keep the glass frame when Windows changes the window state.
        var chrome = (System.Windows.Shell.WindowChrome)System.Windows.Shell.WindowChrome.GetWindowChrome(this).Clone();
        chrome.GlassFrameThickness = new Thickness(-1);
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, chrome);
        DwmSetWindowAttribute(hwnd, cornerPreference, ref rounded, sizeof(int));
        target.BackgroundColor = System.Windows.Media.Colors.Transparent;
        Background = WindowFrame.Background = System.Windows.Media.Brushes.Transparent;
        Resources["SidebarFill"] = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(194, 242, 245, 251));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // Borderless WPF windows may cover the taskbar. Use the current monitor's
    // work area in physical pixels, including when it is left of the primary.
    private IntPtr AdjustMaximizedBounds(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmGetMinMaxInfo = 0x0024;
        const uint nearest = 2;
        if (msg != wmGetMinMaxInfo) return IntPtr.Zero;
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, nearest), ref monitor)) return IntPtr.Zero;
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        info.MaxPosition.X = monitor.Work.Left - monitor.Bounds.Left;
        info.MaxPosition.Y = monitor.Work.Top - monitor.Bounds.Top;
        info.MaxSize.X = monitor.Work.Right - monitor.Work.Left;
        info.MaxSize.Y = monitor.Work.Bottom - monitor.Work.Top;
        var device = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice;
        if (device is null) return IntPtr.Zero;
        var minimum = device.Value.Transform(new Point(MinWidth, MinHeight));
        info.MinTrack.X = (int)Math.Ceiling(minimum.X);
        info.MinTrack.Y = (int)Math.Ceiling(minimum.Y);
        Marshal.StructureToPtr(info, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo { public NativePoint Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Bounds, Work; public uint Flags; }
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private async void WindowLoaded(object sender, RoutedEventArgs e) => await _viewModel.InitializeAsync();
    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.LeftButton != MouseButtonState.Pressed) return;
        if (e.ClickCount == 2) MaximizeWindow(sender, e);
        else DragMove();
    }
    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void DismissEditor(object sender, MouseButtonEventArgs e) => _viewModel.CloseEditorCommand.Execute(null);
    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.HasEditor)
        {
            if (e.Key == Key.Escape && !IsOpenPicker(e.OriginalSource as DependencyObject))
            {
                _viewModel.CloseEditorCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        var search = _viewModel.CurrentPage switch { "accounts" => Accounts.Search, "records" => Activity.Search, _ => null };
        if (search is null) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            search.Focus(); search.SelectAll(); e.Handled = true;
        }
        else if (e.Key == Key.Escape && search.IsKeyboardFocusWithin)
        {
            search.Clear(); e.Handled = true;
        }
    }
    private static bool IsOpenPicker(DependencyObject? node)
    {
        while (node is System.Windows.Media.Visual)
        {
            if (node is System.Windows.Controls.ComboBox { IsDropDownOpen: true }) return true;
            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy) { e.Cancel = true; MessageBox.Show(this, "操作正在进行，请先取消并等待安全收尾后再关闭。", "正在处理", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (_viewModel.Editor?.HasChanges == true && !_viewModel.Confirm("放弃尚未保存的账号修改并关闭？", "关闭切换助手")) e.Cancel = true;
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Vantage.App.ViewModels;

namespace Vantage.App;

public partial class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_MAINWINDOW = 2; // Mica

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow()
    {
        // Display changes are picked up app-wide by DisplayChangeWatcher, window or not.
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is not HwndSource source)
            return;

        // Native Windows frame, themed: dark title bar + system caption buttons + Mica.
        // No custom chrome — the min/max/close buttons are the OS's own.
        RefreshTitleBarTheme();

        if (Vantage.Interop.WindowsVersion.IsWindows11OrGreater)
        {
            var backdrop = DWMSBT_MAINWINDOW;
            DwmSetWindowAttribute(source.Handle, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Tray-first by default: closing the window hides it, the tray keeps Vantage alive.
        // The Settings toggle turns the close button into a real exit instead.
        if (DataContext is MainViewModel { CloseToTray: false })
        {
            ((App)Application.Current).ExitApplication();
            return;
        }
        e.Cancel = true;
        Hide();
    }

    private void OnBrightnessWheel(object sender, System.Windows.Input.MouseWheelEventArgs e) => BrightnessWheel.Handle(sender, e);

    /// <summary>
    /// Re-syncs the DWM dark-title-bar flag with the current app theme. Called at first
    /// show and again whenever the OS theme changes while we're running.
    /// </summary>
    public void RefreshTitleBarTheme()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source)
            return;
        var dark = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Dark ? 1 : 0;
        DwmSetWindowAttribute(source.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }
}

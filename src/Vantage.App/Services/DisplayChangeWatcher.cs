using System.Windows.Interop;
using System.Windows.Threading;

namespace Vantage.App.Services;

/// <summary>
/// Tells the app when the set of screens may have changed — a mode change, a monitor plugged
/// in or unplugged, one switched on or off — whether or not the main window exists.
///
/// Vantage spends most of its life as a tray icon, often started that way at sign-in. Before,
/// only the main window listened for display changes, so a tray-only instance kept whatever it
/// saw at startup: switch the TV on later and its profile stayed greyed out in the tray menu, and
/// its hotkey did nothing. This is a hidden top-level window (a message-only window would miss
/// the broadcasts), and the burst of messages one change produces is folded into one callback.
/// </summary>
public sealed class DisplayChangeWatcher : IDisposable
{
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int WS_POPUP = unchecked((int)0x80000000);

    private readonly HwndSource _source;
    private readonly DispatcherTimer _debounce;

    public DisplayChangeWatcher(Action onChanged)
    {
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            onChanged();
        };

        _source = new HwndSource(new HwndSourceParameters("VantageDisplayWatcher")
        {
            Width = 0,
            Height = 0,
            WindowStyle = WS_POPUP, // never shown
        });
        _source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // DBT_DEVNODES_CHANGED is broadcast for any device, monitors included: it is what
        // announces a monitor being plugged in while it is not part of the desktop.
        if (msg == WM_DISPLAYCHANGE || (msg == WM_DEVICECHANGE && wParam.ToInt32() == DBT_DEVNODES_CHANGED))
        {
            _debounce.Stop();
            _debounce.Start();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _debounce.Stop();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}

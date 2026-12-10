using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Vantage.App.Services;

/// <summary>
/// Hands memory back to Windows once nothing of Vantage is on screen. A tray app spends almost
/// all its time idle, but the pages it touched while drawing a window or the tray menu stay in
/// its working set (what Task Manager shows) until Windows needs them. A while after the last
/// window or menu closes they're given back; anything touched again is faulted back in from
/// memory, which measured about 5 ms for showing the main window again.
/// </summary>
public static class MemoryTrimmer
{
    /// <summary>Long enough that closing and quickly reopening the window never pays for it.</summary>
    public static TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>True while a window or the tray menu is showing; set by the app.</summary>
    public static Func<bool>? IsInUse { get; set; }

    private static DispatcherTimer? _timer;

    /// <summary>Trims after <see cref="Delay"/>, unless something is showing by then. Restarts the wait.</summary>
    public static void Schedule()
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Delay };
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                if (IsInUse?.Invoke() != true)
                    Trim();
            };
        }
        _timer.Interval = Delay;
        _timer.Stop();
        _timer.Start();
    }

    public static void Trim()
    {
        // A full collection first, so freed managed memory is returned rather than paged out.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr process, nint minimum, nint maximum, uint flags);
}

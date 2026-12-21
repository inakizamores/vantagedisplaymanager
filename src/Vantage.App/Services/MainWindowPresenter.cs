using System.Windows;

namespace Vantage.App.Services;

/// <summary>
/// Creates the main window on first use, shows it again after it was hidden to the tray, and
/// makes sure only one show is in progress at a time.
/// </summary>
/// <remarks>
/// The one-at-a-time rule is the point of this class. WPF only records a window's native
/// source after <c>new HwndSource(...)</c> returns. If anything pumps messages while that
/// HWND is being created, a second tray click can arrive in the middle of the first
/// <see cref="Window.Show"/>. Calling <see cref="Window.Show"/> on the same window from there
/// builds a second source with the window as its root, and when the first call resumes WPF
/// throws "The root Visual of a VisualTarget cannot have a parent". Ignoring the nested
/// request is enough, because the outer call is already showing the window.
/// </remarks>
public sealed class MainWindowPresenter<TWindow> where TWindow : Window
{
    private readonly Func<TWindow> _create;
    private readonly Action<TWindow>? _onCreated;
    private bool _showing;

    /// <param name="create">Builds a new window. Called on first show and after a real close.</param>
    /// <param name="onCreated">Wires up a freshly built window before it is shown.</param>
    public MainWindowPresenter(Func<TWindow> create, Action<TWindow>? onCreated = null)
    {
        _create = create;
        _onCreated = onCreated;
    }

    /// <summary>The live window, or null before the first show and after it was closed.</summary>
    public TWindow? Window { get; private set; }

    /// <summary>True while a show is in progress (a nested request is ignored then).</summary>
    public bool IsShowing => _showing;

    public void Show()
    {
        if (_showing)
            return;

        _showing = true;
        try
        {
            if (Window is { } existing)
            {
                existing.Show();
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            var window = _create();
            Window = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(Window, window))
                    Window = null;
            };
            _onCreated?.Invoke(window);

            try
            {
                window.Show();
            }
            catch
            {
                // A window whose first show failed is half built and can't be shown again.
                // Drop it so the next click starts from a fresh one.
                if (ReferenceEquals(Window, window))
                    Window = null;
                throw;
            }
        }
        finally
        {
            _showing = false;
        }
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Vantage.App.Services;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// The tray crash of 2026-12-19: "The root Visual of a VisualTarget cannot have a parent",
/// thrown from Window.Show after a tray click. A second click reached ShowMainWindow while the
/// first Show was still creating the window's HWND, and the nested Show built a second
/// HwndSource for the same window.
///
/// The tests recreate that moment with a thread-local CBT hook, which Windows calls from
/// inside CreateWindowEx, before the call that creates the window's HWND returns. They use a
/// plain off-screen Window, never the real App or MainWindow, so nothing touches user data.
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class MainWindowReentrancyTests
{
    [Fact]
    public void Wpf_itself_throws_when_Show_reenters_during_hwnd_creation()
    {
        // The control: proves the hook reproduces the logged crash, so the next test means
        // something.
        RunOnSta(() =>
        {
            WarmUp();
            var window = OffScreenWindow();

            ArgumentException? thrown;
            using (OnNextTopLevelWindowCreation(() => window.Show()))
                thrown = Assert.Throws<ArgumentException>(() => window.Show());

            Assert.Contains("CompositionTarget.SetRootVisual", thrown.StackTrace);
        });
    }

    [Fact]
    public void Presenter_ignores_a_show_that_arrives_during_the_first_show()
    {
        RunOnSta(() =>
        {
            WarmUp();
            var created = 0;
            MainWindowPresenter<Window>? presenter = null;
            presenter = new MainWindowPresenter<Window>(() =>
            {
                created++;
                return OffScreenWindow();
            });

            var reentered = false;
            var showingDuringReentry = false;
            using (OnNextTopLevelWindowCreation(() =>
            {
                reentered = true;
                showingDuringReentry = presenter.IsShowing;
                presenter.Show();
            }))
            {
                presenter.Show();
            }

            Assert.True(reentered, "the hook never fired, so nothing was tested");
            Assert.True(showingDuringReentry);
            Assert.Equal(1, created);
            Assert.NotNull(presenter.Window);
            Assert.True(presenter.Window.IsVisible);
            Assert.False(presenter.IsShowing);
        });
    }

    [Fact]
    public void Presenter_reuses_a_hidden_window_and_rebuilds_after_a_close()
    {
        RunOnSta(() =>
        {
            var created = 0;
            var presenter = new MainWindowPresenter<Window>(() =>
            {
                created++;
                return OffScreenWindow();
            });

            presenter.Show();
            var first = presenter.Window;
            first!.Hide();
            presenter.Show();
            Assert.Same(first, presenter.Window);
            Assert.True(first.IsVisible);
            Assert.Equal(1, created);

            first.Close();
            Assert.Null(presenter.Window);
            presenter.Show();
            Assert.NotSame(first, presenter.Window);
            Assert.Equal(2, created);
        });
    }

    [Fact]
    public void Presenter_drops_a_window_whose_first_show_failed()
    {
        RunOnSta(() =>
        {
            var presenter = new MainWindowPresenter<Window>(OffScreenWindow, window =>
                window.SourceInitialized += (_, _) => throw new InvalidOperationException("boom"));

            Assert.Throws<InvalidOperationException>(presenter.Show);
            Assert.Null(presenter.Window);
            Assert.False(presenter.IsShowing);
        });
    }

    private static Window OffScreenWindow() => new()
    {
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = -20000,
        Top = -20000,
        Width = 120,
        Height = 80,
        WindowStyle = WindowStyle.None,
        ShowInTaskbar = false,
        ShowActivated = false,
    };

    /// <summary>
    /// Creates the thread's dispatcher and media windows first, so the hook only sees the
    /// window under test.
    /// </summary>
    private static void WarmUp()
    {
        var window = OffScreenWindow();
        window.Show();
        window.Close();
    }

    private static void RunOnSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                // Half-built windows from the control test leave sources behind.
                foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>().ToList())
                {
                    try { source.Dispose(); } catch { /* best effort */ }
                }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // ---- CBT hook: run an action from inside the next top-level CreateWindowEx ----

    private const int WH_CBT = 5;
    private const int HCBT_CREATEWND = 3;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private static IDisposable OnNextTopLevelWindowCreation(Action action) => new CreationHook(action);

    private sealed class CreationHook : IDisposable
    {
        private readonly Action _action;
        private readonly HookProc _proc; // kept alive for as long as the hook is installed
        private readonly IntPtr _hook;
        private bool _armed = true;
        private Exception? _failure;

        public CreationHook(Action action)
        {
            _action = action;
            _proc = Callback;
            _hook = SetWindowsHookEx(WH_CBT, _proc, IntPtr.Zero, GetCurrentThreadId());
            if (_hook == IntPtr.Zero)
                throw new InvalidOperationException($"SetWindowsHookEx failed ({Marshal.GetLastWin32Error()}).");
        }

        private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code == HCBT_CREATEWND && _armed && IsTopLevel(lParam))
            {
                _armed = false;
                // An exception must not cross back into user32.
                try { _action(); }
                catch (Exception ex) { _failure = ex; }
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        private static bool IsTopLevel(IntPtr cbtCreateWnd)
        {
            // CBT_CREATEWND { CREATESTRUCT* lpcs; HWND hwndInsertAfter; }
            // CREATESTRUCT { lpCreateParams; hInstance; hMenu; hwndParent; ... }
            var createStruct = Marshal.ReadIntPtr(cbtCreateWnd);
            var parent = Marshal.ReadIntPtr(createStruct, 3 * IntPtr.Size);
            return parent != HWND_MESSAGE;
        }

        public void Dispose()
        {
            UnhookWindowsHookEx(_hook);
            GC.KeepAlive(_proc);
            if (_failure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(_failure).Throw();
        }
    }
}

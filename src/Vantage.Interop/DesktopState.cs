using System.Runtime.InteropServices;
using System.Text;

namespace Vantage.Interop;

/// <summary>
/// Whether Windows will accept display changes right now. While the lock screen, the screen saver
/// or a UAC prompt has the input, mode and HDR changes are refused with nothing but a generic
/// failure — and the GPU vendor API is <i>not</i> refused, so half an apply would go through.
/// </summary>
public static class DesktopState
{
    private const int ErrorAccessDenied = 5;
    private const int UoiName = 2;
    private const uint DesktopReadObjects = 0x0001;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformationW(IntPtr obj, int index, StringBuilder info, int bytes, out int needed);

    public static bool AcceptsDisplayChanges
    {
        get
        {
            var desktop = OpenInputDesktop(0, false, DesktopReadObjects);
            if (desktop == IntPtr.Zero)
                return Accepts(null, Marshal.GetLastWin32Error());
            try
            {
                var name = new StringBuilder(128);
                return Accepts(
                    GetUserObjectInformationW(desktop, UoiName, name, name.Capacity * sizeof(char), out _) ? name.ToString() : null,
                    error: 0);
            }
            finally
            {
                CloseDesktop(desktop);
            }
        }
    }

    /// <summary>
    /// The lock screen and UAC deny access; a screen saver is a desktop of its own. Anything we
    /// can't make sense of is let through: an apply that fails says so, while one that is refused
    /// for no reason would leave the user with no way to switch at all.
    /// </summary>
    internal static bool Accepts(string? desktopName, int error) => desktopName is { Length: > 0 }
        ? string.Equals(desktopName, "Default", StringComparison.OrdinalIgnoreCase)
        : error != ErrorAccessDenied;
}

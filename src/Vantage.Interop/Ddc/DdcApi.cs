using System.Runtime.InteropServices;
using System.Text;

namespace Vantage.Interop.Ddc;

/// <summary>A physical monitor reachable over DDC/CI, with the identity needed to tell which display it is.</summary>
/// <param name="Handle">dxva2 physical monitor handle — release with <see cref="DdcApi.Release"/>.</param>
/// <param name="GdiDeviceName">The desktop source it belongs to, e.g. <c>\\.\DISPLAY1</c>.</param>
/// <param name="MonitorDevicePath">Monitor interface path (<c>\\?\DISPLAY#SAM7463#...#{e6f07b5f-...}</c>), the same string CCD reports as the target's monitor device path.</param>
/// <param name="Description">The driver's description of the monitor.</param>
public sealed record PhysicalMonitor(IntPtr Handle, string GdiDeviceName, string MonitorDevicePath, string Description);

/// <summary>Result of reading a VCP feature.</summary>
public readonly record struct VcpValue(uint Current, uint Maximum);

/// <summary>
/// DDC/CI over the Windows monitor configuration API (dxva2.dll). No admin rights, no vendor
/// libraries. Every call goes to the monitor over I²C and takes ~40–50 ms (capabilities can take
/// seconds), so callers must stay off the UI thread and serialize calls — see
/// <c>Vantage.Core.Services.MonitorControls</c>.
///
/// Only monitors that are part of the desktop are reachable: dxva2 hands out handles per
/// <c>HMONITOR</c>, and a switched-off display has none.
/// </summary>
public static class DdcApi
{
    public const byte VcpBrightness = 0x10;
    public const byte VcpContrast = 0x12;
    public const byte VcpInputSource = 0x60;

    /// <summary>
    /// Every physical monitor on the desktop, paired with its monitor device path. Pairing follows
    /// Monitorian and Twinkle Tray: the k-th physical monitor of a source is the k-th active
    /// monitor device of that source. Where the counts disagree the source is skipped rather than
    /// guessed at. The caller owns the handles and must <see cref="Release"/> them.
    /// </summary>
    public static List<PhysicalMonitor> Enumerate()
    {
        var result = new List<PhysicalMonitor>();
        var monitors = new List<IntPtr>();
        NativeDdc.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            monitors.Add(h);
            return true;
        }, IntPtr.Zero);

        foreach (var hMonitor in monitors)
        {
            var info = new NativeDdc.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeDdc.MONITORINFOEX>() };
            if (!NativeDdc.GetMonitorInfo(hMonitor, ref info))
                continue;
            var gdi = info.szDevice;

            if (!NativeDdc.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) || count == 0)
                continue;
            var physical = new NativeDdc.PHYSICAL_MONITOR[count];
            if (!NativeDdc.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical))
                continue;

            var paths = ActiveMonitorPaths(gdi);
            if (paths.Count != physical.Length)
            {
                // Can't tell which handle is which monitor: don't guess. Release and move on.
                NativeDdc.DestroyPhysicalMonitors(count, physical);
                continue;
            }

            for (var k = 0; k < physical.Length; k++)
                result.Add(new PhysicalMonitor(physical[k].hPhysicalMonitor, gdi, paths[k], physical[k].szPhysicalMonitorDescription ?? ""));
        }
        return result;
    }

    /// <summary>Monitor interface paths of the active monitors attached to a desktop source, in enumeration order.</summary>
    private static List<string> ActiveMonitorPaths(string gdiDeviceName)
    {
        var paths = new List<string>();
        for (uint j = 0; ; j++)
        {
            var dd = new NativeDdc.DISPLAY_DEVICE { cb = Marshal.SizeOf<NativeDdc.DISPLAY_DEVICE>() };
            if (!NativeDdc.EnumDisplayDevices(gdiDeviceName, j, ref dd, NativeDdc.EDD_GET_DEVICE_INTERFACE_NAME))
                break;
            if ((dd.StateFlags & NativeDdc.DISPLAY_DEVICE_ACTIVE) != 0)
                paths.Add(dd.DeviceID ?? "");
        }
        return paths;
    }

    public static void Release(PhysicalMonitor monitor) => NativeDdc.DestroyPhysicalMonitor(monitor.Handle);

    public static void Release(IEnumerable<PhysicalMonitor> monitors)
    {
        foreach (var m in monitors)
            Release(m);
    }

    /// <summary>Reads a VCP feature. Returns null when the monitor doesn't answer or doesn't support it.</summary>
    public static VcpValue? Get(IntPtr handle, byte code, out int error)
    {
        if (NativeDdc.GetVCPFeatureAndVCPFeatureReply(handle, code, out _, out var current, out var maximum))
        {
            error = 0;
            return new VcpValue(current, maximum);
        }
        error = Marshal.GetLastWin32Error();
        return null;
    }

    /// <summary>Writes a VCP feature. True when the monitor acknowledged it (which is not proof it acted on it).</summary>
    public static bool Set(IntPtr handle, byte code, uint value, out int error)
    {
        if (NativeDdc.SetVCPFeature(handle, code, value))
        {
            error = 0;
            return true;
        }
        error = Marshal.GetLastWin32Error();
        return false;
    }

    /// <summary>The monitor's MCCS capabilities string, or null. Can take several seconds.</summary>
    public static string? Capabilities(IntPtr handle)
    {
        if (!NativeDdc.GetCapabilitiesStringLength(handle, out var length) || length == 0 || length > 64 * 1024)
            return null;
        var buffer = new byte[length];
        if (!NativeDdc.CapabilitiesRequestAndCapabilitiesReply(handle, buffer, length))
            return null;
        var end = Array.IndexOf(buffer, (byte)0);
        return Encoding.ASCII.GetString(buffer, 0, end < 0 ? buffer.Length : end);
    }
}

internal static class NativeDdc
{
    public const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;
    public const int DISPLAY_DEVICE_ACTIVE = 0x00000001;

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyPhysicalMonitor(IntPtr hMonitor);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte bVCPCode, out uint pvct, out uint pdwCurrentValue, out uint pdwMaximumValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCapabilitiesStringLength(IntPtr hMonitor, out uint pdwCapabilitiesStringLengthInCharacters);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr hMonitor, [Out] byte[] pszASCIICapabilitiesString, uint dwCapabilitiesStringLengthInCharacters);
}

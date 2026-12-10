using System.Management;

namespace Vantage.Core.Services;

/// <summary>
/// Brightness of a laptop's built-in panel. Those have no DDC/CI; Windows exposes them through
/// WMI instead (root\wmi: WmiMonitorBrightness / WmiMonitorBrightnessMethods), whose instance
/// names start with the panel's PnP instance path. Fails soft: null / false when unsupported.
/// </summary>
internal static class PanelBrightness
{
    public static int? Get(string deviceInstanceId)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi",
                "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
            foreach (ManagementObject o in searcher.Get())
            {
                using (o)
                {
                    if (Matches(o, deviceInstanceId))
                        return Convert.ToInt32(o["CurrentBrightness"]);
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLog.Write(nameof(PanelBrightness), $"WMI brightness read failed: {ex.Message}");
        }
        return null;
    }

    public static bool Set(string deviceInstanceId, int percent)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi",
                "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
            foreach (ManagementObject o in searcher.Get())
            {
                using (o)
                {
                    if (!Matches(o, deviceInstanceId))
                        continue;
                    o.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)Math.Clamp(percent, 0, 100)]);
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLog.Write(nameof(PanelBrightness), $"WMI brightness write failed: {ex.Message}");
        }
        return false;
    }

    private static bool Matches(ManagementObject o, string deviceInstanceId) =>
        o["InstanceName"] is string name && name.StartsWith(deviceInstanceId, StringComparison.OrdinalIgnoreCase);
}

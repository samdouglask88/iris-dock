using System.Management;
using System.Runtime.InteropServices;

namespace Iris.Dock;

internal static class DisplayBrightness
{
    private const uint DdcBrightness = 0x02;

    public static int? Read(DisplayMonitor monitor) =>
        ReadInternal(monitor, null)?.Level ?? ReadExternal(monitor.Handle, null)?.Level;

    public static bool Set(DisplayMonitor monitor, int percent)
    {
        var value = Math.Clamp(percent, 0, 100);
        return (ReadInternal(monitor, value) ?? ReadExternal(monitor.Handle, value)) is { Applied: true };
    }

    private static (int Level, bool Applied)? ReadInternal(DisplayMonitor monitor, int? value)
    {
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        if (!EnumDisplayDevices(monitor.Device, 0, ref device, 1))
            return null;
        // EDD_GET_DEVICE_INTERFACE_NAME gives a PnP interface path. WMI uses the
        // same device instance path followed by an instance number.
        var parts = device.DeviceId.Split('#');
        if (parts.Length < 4 || !parts[0].StartsWith(@"\\?\", StringComparison.Ordinal))
            return null;
        var instance = $@"{parts[0][4..]}\{parts[1]}\{parts[2]}";

        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi",
                "SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE");
            using var results = searcher.Get();
            foreach (ManagementObject panel in results)
            using (panel)
            {
                if (panel["InstanceName"] is not string name ||
                    !name.StartsWith(instance + "_", StringComparison.OrdinalIgnoreCase) ||
                    panel["CurrentBrightness"] is not byte level)
                    continue;

                return (level, value is { } percent && SetInternal(name, percent));
            }
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException) { }
        return null;
    }

    private static bool SetInternal(string name, int percent)
    {
        using var searcher = new ManagementObjectSearcher(@"root\wmi",
            "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
        using var results = searcher.Get();
        foreach (ManagementObject panel in results)
        using (panel)
        {
            if (!string.Equals((string?)panel["InstanceName"], name, StringComparison.OrdinalIgnoreCase))
                continue;
            try { return panel.InvokeMethod("WmiSetBrightness", [0u, (byte)percent]) is uint status && status == 0; }
            catch (ManagementException) { return false; }
        }
        return false;
    }

    private static (int Level, bool Applied)? ReadExternal(nint monitor, int? value)
    {
        // A cloned display can map to several physical monitors. Only act on
        // a unique target so a slider cannot change the other screen.
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count != 1)
            return null;
        var physical = new PhysicalMonitor[1];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, physical))
            return null;

        try
        {
            var handle = physical[0].Handle;
            if (!GetMonitorCapabilities(handle, out var capabilities, out _) || (capabilities & DdcBrightness) == 0 ||
                !GetMonitorBrightness(handle, out var min, out var current, out var max) || max <= min)
                return null;
            var range = (double)max - min;
            var level = (int)Math.Round(Math.Clamp(((double)current - min) / range, 0, 1) * 100);
            var applied = value is { } percent && SetMonitorBrightness(handle, min + (uint)Math.Round(range * percent / 100));
            return (level, applied);
        }
        finally { DestroyPhysicalMonitors(count, physical); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice display, uint flags);

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);

    [DllImport("dxva2.dll")]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorCapabilities(nint monitor, out uint capabilities, out uint temperatures);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint current, out uint max);

    [DllImport("dxva2.dll")]
    private static extern bool SetMonitorBrightness(nint monitor, uint brightness);
}

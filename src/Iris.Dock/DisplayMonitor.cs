using System.Runtime.InteropServices;
using System.Windows;

namespace Iris.Dock;

internal sealed record DisplayMonitor(nint Handle, string Device, Rect Bounds, Rect WorkArea, bool IsPrimary, string? HardwareId)
{
    public string PreferenceId => HardwareId ?? Device;
    public string Label => Device.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase)
        ? "Tela " + Device[11..] : Device;

    public static IReadOnlyList<DisplayMonitor> All()
    {
        var monitors = new List<DisplayMonitor>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            if (Read(handle) is { } monitor)
                monitors.Add(monitor);
            return true;
        }, 0);
        return monitors;
    }

    public static nint HandleForWindow(nint window) => MonitorFromWindow(window, 2);

    public static DisplayMonitor? ForWindow(nint window) => Read(HandleForWindow(window));

    private static DisplayMonitor? Read(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == 0 || !GetMonitorInfo(handle, ref info))
            return null;

        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        const uint DeviceInterfaceName = 1;
        var hardwareId = EnumDisplayDevices(info.Device, 0, ref device, DeviceInterfaceName) &&
            !string.IsNullOrWhiteSpace(device.DeviceId) ? device.DeviceId : null;
        return new DisplayMonitor(handle, info.Device, info.Bounds.ToRect(), info.Work.ToRect(),
            (info.Flags & 1) != 0, hardwareId);
    }

    public static void MoveWindow(nint window, int x, int y) =>
        SetWindowPos(window, 0, x, y, 0, 0, 0x0015); // No size, z-order, or activation changes.

    public static void PlaceWindow(nint window, Rect bounds) =>
        SetWindowPos(window, 0, (int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height, 0x0014);

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rectangle, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice display, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public DesktopWindows.NativeRect Bounds, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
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
}

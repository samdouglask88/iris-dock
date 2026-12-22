using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Iris.Dock;

internal static class WindowsStart
{
    public static void Open()
    {
        const ushort WindowsKey = 0x5B;
        const uint Extended = 1, KeyUp = 2;
        Input[] inputs =
        [
            new() { Type = 1, Data = new() { Key = new() { VirtualKey = WindowsKey, Flags = Extended } } },
            new() { Type = 1, Data = new() { Key = new() { VirtualKey = WindowsKey, Flags = Extended | KeyUp } } },
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    public static bool IsSurface(nint window, bool requireVisible = true)
    {
        if (window == 0 || (requireVisible && !IsWindowVisible(window)) ||
            GetWindowThreadProcessId(window, out var processId) == 0)
            return false;
        if (requireVisible && DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName is "StartMenuExperienceHost" or "SearchApp" or "SearchHost";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Key;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort VirtualKey, Scan; public uint Flags, Time; public nuint Data; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public nuint Data; }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}

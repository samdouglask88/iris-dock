using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Iris.Dock;

internal sealed record DesktopWindow(nint Handle, string Title, string WindowClass, IReadOnlySet<string> Processes)
{
    public bool HasProcess(string name) => Processes.Contains(name);
}

internal sealed record DesktopSnapshot(nint Foreground, IReadOnlyList<DesktopWindow> Windows);

internal static class DesktopWindows
{
    private const int ExtendedStyle = -20;
    private const int ToolWindow = 0x80;
    private const int AppWindow = 0x40000;
    private const uint WindowOwner = 4;
    private const int Cloaked = 14;
    private const int Restore = 9;

    public static DesktopSnapshot Capture()
    {
        var foreground = GetAncestor(GetForegroundWindow(), 2);
        var windows = new List<DesktopWindow>();
        var namesByPid = new Dictionary<uint, string?>();

        string? ProcessName(nint handle)
        {
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId)
                return null;

            if (namesByPid.TryGetValue(pid, out var name))
                return name;

            try
            {
                using var process = Process.GetProcessById((int)pid);
                name = process.ProcessName;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                name = null;
            }

            namesByPid.Add(pid, name);
            return name;
        }

        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || IsCloaked(handle))
                return true;

            var style = GetWindowLong(handle, ExtendedStyle);
            if ((style & AppWindow) == 0 &&
                ((style & ToolWindow) != 0 || GetWindow(handle, WindowOwner) != 0))
                return true;

            var title = new StringBuilder(512);
            if (GetWindowText(handle, title, title.Capacity) == 0 || string.IsNullOrWhiteSpace(title.ToString()))
                return true;

            var process = ProcessName(handle);
            if (process is null)
                return true;

            var windowClass = new StringBuilder(128);
            GetClassName(handle, windowClass, windowClass.Capacity);
            var className = windowClass.ToString();
            var processes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { process };
            if (className == "ApplicationFrameWindow")
            {
                EnumChildWindows(handle, (child, _) =>
                {
                    if (ProcessName(child) is { } childProcess)
                        processes.Add(childProcess);
                    return true;
                }, 0);
            }

            windows.Add(new DesktopWindow(handle, title.ToString(), className, processes));
            return true;
        }, 0);

        return new DesktopSnapshot(foreground, windows);
    }

    public static bool Exists(nint handle) => IsWindow(handle);

    public static bool IsForeground(nint handle) => GetAncestor(GetForegroundWindow(), 2) == handle;

    public static bool Activate(nint handle)
    {
        if (!Exists(handle))
            return false;

        if (IsIconic(handle))
            ShowWindowAsync(handle, Restore);

        return SetForegroundWindow(handle) || IsForeground(handle);
    }

    private static bool IsCloaked(nint handle) =>
        DwmGetWindowAttribute(handle, Cloaked, out var state, sizeof(int)) == 0 && state != 0;

    private delegate bool WindowCallback(nint handle, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint handle);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint handle);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint handle);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint handle, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint handle, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(nint handle, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint handle, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint handle, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint handle, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint handle);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint handle, int attribute, out int value, int size);
}

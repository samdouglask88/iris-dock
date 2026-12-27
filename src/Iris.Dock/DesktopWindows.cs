using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace Iris.Dock;

internal sealed record DesktopWindow(
    nint Handle, string Title, string WindowClass, IReadOnlySet<string> Processes,
    string MainProcess, string? Executable, string? AppId, string? PackageAppId)
{
    public bool HasProcess(string name) => Processes.Contains(name);
    public string AppKey => string.IsNullOrWhiteSpace(AppId) ? PackageAppId ?? Executable ?? MainProcess : AppId;
}

internal sealed record DesktopSnapshot(nint Foreground, IReadOnlyList<DesktopWindow> Windows);

internal static class DesktopWindows
{
    private const int ExtendedStyle = -20;
    private const int ToolWindow = 0x80;
    private const int AppWindow = 0x40000;

    internal static void MarkAsToolWindow(nint handle, bool mouseTransparent = false)
    {
        var style = GetWindowLong(handle, ExtendedStyle);
        const int TransparentWithoutActivation = 0x08000020;
        var flags = mouseTransparent ? ToolWindow | TransparentWithoutActivation : ToolWindow;
        SetWindowLong(handle, ExtendedStyle, (style & ~AppWindow) | flags);
    }
    private const uint WindowOwner = 4;
    private const int Cloaked = 14;
    private const int ExtendedFrameBounds = 9;
    private const int Restore = 9;
    private const int Minimize = 6;
    private static readonly Dictionary<nint, (uint Pid, string? AppId)> IdsByWindow = [];

    public static DesktopSnapshot Capture()
    {
        var foreground = GetAncestor(GetForegroundWindow(), 2);
        var windows = new List<DesktopWindow>();
        var processesByPid = new Dictionary<uint, (string Name, string? Path, string? PackageAppId)?>();

        (string Name, string? Path, string? PackageAppId)? FindProcess(nint handle)
        {
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId)
                return null;

            if (processesByPid.TryGetValue(pid, out var details))
                return details;

            try
            {
                var (path, appId) = ProcessIdentity(pid);
                if (path is not null)
                    details = (Path.GetFileNameWithoutExtension(path), path, appId);
                else
                {
                    using var process = Process.GetProcessById((int)pid);
                    details = (process.ProcessName, null, appId);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                details = null;
            }

            processesByPid.Add(pid, details);
            return details;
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

            if (FindProcess(handle) is not { } process)
                return true;

            var windowClass = new StringBuilder(128);
            GetClassName(handle, windowClass, windowClass.Capacity);
            var className = windowClass.ToString();
            var main = process;
            var processes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { process.Name };
            if (className == "ApplicationFrameWindow")
            {
                EnumChildWindows(handle, (child, _) =>
                {
                    if (FindProcess(child) is { } childProcess && processes.Add(childProcess.Name) && main == process)
                        main = childProcess;
                    return true;
                }, 0);
            }

            GetWindowThreadProcessId(handle, out var pid);
            if (!IdsByWindow.TryGetValue(handle, out var id) || id.Pid != pid)
            {
                id = (pid, ShellIcons.ReadAppId(handle));
                IdsByWindow[handle] = id;
            }
            windows.Add(new DesktopWindow(handle, title.ToString(), className, processes, main.Name, main.Path,
                id.AppId, main.PackageAppId));
            return true;
        }, 0);

        var handles = windows.Select(window => window.Handle).ToHashSet();
        foreach (var handle in IdsByWindow.Keys.Where(handle => !handles.Contains(handle)).ToArray())
            IdsByWindow.Remove(handle);
        return new DesktopSnapshot(foreground, windows);
    }

    private static (string? Path, string? PackageAppId) ProcessIdentity(uint pid)
    {
        const uint QueryLimitedInformation = 0x1000;
        var process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process == 0)
            return (null, null);

        try
        {
            var path = new StringBuilder(1024);
            var length = (uint)path.Capacity;
            var executable = QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
            var appId = new StringBuilder(256);
            var appIdLength = (uint)appId.Capacity;
            return (executable, GetApplicationUserModelId(process, ref appIdLength, appId) == 0
                ? appId.ToString() : null);
        }
        finally { CloseHandle(process); }
    }

    public static bool Exists(nint handle) => IsWindow(handle);
    public static bool IsMinimized(nint handle) => IsIconic(handle);
    internal static void MoveToMonitor(nint handle, DisplayMonitor monitor)
    {
        if (!Exists(handle)) return;
        ShowWindowAsync(handle, Restore);
        var bounds = VisualBounds(handle);
        MoveWindowToMonitor(handle, (int)monitor.WorkArea.Left + 20, (int)monitor.WorkArea.Top + 20,
            (int)Math.Min(bounds.Width, monitor.WorkArea.Width - 40), (int)Math.Min(bounds.Height, monitor.WorkArea.Height - 40), true);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="MoveWindow")]
    private static extern bool MoveWindowToMonitor(nint handle, int x, int y, int width, int height, bool repaint);

    public static void Maximize(nint handle) { if (Exists(handle)) ShowWindowAsync(handle, 3); }
    public static void CloseNormally(nint handle) { if (Exists(handle)) PostMessage(handle, 0x0010, 0, 0); }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(nint handle, uint message, nint wParam, nint lParam);

    public static bool MinimizeWindow(nint handle) => Exists(handle) && ShowWindowAsync(handle, Minimize);
    public static nint Foreground => GetAncestor(GetForegroundWindow(), 2);

    public static bool IsFullScreen(nint handle, Rect monitor)
    {
        const int Style = -16, Caption = 0x00C00000;
        if (handle == 0 || handle == GetShellWindow() || !IsWindowVisible(handle) || IsCloaked(handle) ||
            (IsZoomed(handle) && (GetWindowLong(handle, Style) & Caption) != 0))
            return false;

        // DWM bounds omit the invisible resize frame of a maximized window.
        var bounds = VisualBounds(handle);
        const int tolerance = 2;
        if (bounds.IsEmpty || bounds.Left > monitor.Left + tolerance || bounds.Top > monitor.Top + tolerance ||
            bounds.Right < monitor.Right - tolerance || bounds.Bottom < monitor.Bottom - tolerance)
            return false;

        var className = new StringBuilder(128);
        GetClassName(handle, className, className.Capacity);
        return className.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    public static Rect VisualBounds(nint handle)
    {
        if (!IsWindow(handle) || IsIconic(handle))
            return Rect.Empty;

        if (DwmGetWindowRect(handle, ExtendedFrameBounds, out var rect, Marshal.SizeOf<NativeRect>()) != 0 &&
            !GetWindowRect(handle, out rect))
            return Rect.Empty;
        return rect.ToRect();
    }

    public static Rect RestoreBounds(nint handle)
    {
        var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(handle, ref placement))
            return Rect.Empty;

        var bounds = placement.Normal.ToRect();
        if (bounds.IsEmpty || (GetWindowLong(handle, ExtendedStyle) & ToolWindow) != 0)
            return bounds;

        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfo(MonitorFromWindow(handle, 2), ref monitor))
            bounds.Offset(monitor.Work.Left - monitor.Monitor.Left, monitor.Work.Top - monitor.Monitor.Top);
        return bounds;
    }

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
    private static extern bool IsZoomed(nint handle);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint handle, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint handle, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(nint handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", ExactSpelling = true)]
    private static extern int SetWindowLong(nint handle, int index, int value);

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

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(nint process, ref uint length, StringBuilder appId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowRect(nint handle, int attribute, out NativeRect value, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint handle, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(nint handle, ref WindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint handle, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect ToRect() => Right > Left && Bottom > Top
            ? new Rect(Left, Top, Right - Left, Bottom - Top) : Rect.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Length, Flags, Show;
        public int MinimX, MinimY, MaximX, MaximY;
        public NativeRect Normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public int Flags;
    }
}

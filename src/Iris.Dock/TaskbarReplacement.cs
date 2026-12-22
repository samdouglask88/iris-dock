using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace Iris.Dock;

internal sealed class TaskbarReplacement : IDisposable
{
    private const string WatchdogArgument = "--taskbar-watchdog";
    private const uint GetState = 4;
    private const uint SetState = 10;
    private const uint AutoHide = 1;
    private const uint StateMask = 3;
    private const int Hide = 0;
    private const int ShowWithoutActivation = 8;
    private readonly EventWaitHandle _ready;
    private readonly EventWaitHandle _stop;
    private readonly Process _watchdog;
    private readonly Snapshot _original;
    private bool _disposed;

    private TaskbarReplacement(EventWaitHandle ready, EventWaitHandle stop, Process watchdog, Snapshot original)
    {
        _ready = ready;
        _stop = stop;
        _watchdog = watchdog;
        _original = original;
    }

    public bool IsRunning => !_disposed && !_watchdog.HasExited;
    public bool IsReady => IsRunning && _ready.WaitOne(0);

    public static IReadOnlyList<Rect> VisibleTrayBounds()
    {
        var bounds = new List<Rect>();
        foreach (var taskbar in FindTaskbars())
        {
            if (IsWindowVisible(taskbar) && GetWindowRect(taskbar, out var native))
                bounds.Add(native.ToRect());
        }
        return bounds;
    }

    public static TaskbarReplacement? Start()
    {
        var taskbars = FindTaskbars();
        if (taskbars.Count == 0 || Environment.ProcessPath is not { } executable)
            return null;

        var original = new Snapshot(ReadState(taskbars[0]),
            taskbars.ToDictionary(handle => (long)handle, IsWindowVisible));
        var token = Guid.NewGuid().ToString("N");
        var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token, "ready"));
        var stop = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token, "stop"));
        Process? watchdog = null;
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,
                    typeof(TaskbarReplacement).Assembly.GetName().Name + ".dll"));
            start.ArgumentList.Add(WatchdogArgument);
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(token);
            start.ArgumentList.Add(original.State.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(JsonSerializer.Serialize(original.Visibility));
            watchdog = Process.Start(start);
            return watchdog is not null ? new TaskbarReplacement(ready, stop, watchdog, original) : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
        finally
        {
            if (watchdog is null)
            {
                ready.Dispose();
                stop.Dispose();
            }
        }
    }

    public static void RunWatchdog(string[] args)
    {
        if (args.Length != 5 || args[0] != WatchdogArgument ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parentId) ||
            !Guid.TryParseExact(args[2], "N", out _) ||
            !uint.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var state) ||
            (state & ~StateMask) != 0)
            return;

        try
        {
            // Keep the session mutex open until Explorer has its original state back.
            using var instance = Mutex.OpenExisting(Program.InstanceName);
            using var ready = EventWaitHandle.OpenExisting(EventName(args[2], "ready"));
            using var stop = EventWaitHandle.OpenExisting(EventName(args[2], "stop"));
            using var parent = Process.GetProcessById(parentId);
            if (JsonSerializer.Deserialize<Dictionary<long, bool>>(args[4]) is { } visibility)
                Watch(parent, ready, stop, new Snapshot(state, visibility));
        }
        catch (Exception exception) when (exception is WaitHandleCannotBeOpenedException or ArgumentException or InvalidOperationException or JsonException)
        {
            // The dock ended before the watchdog was able to take over.
        }
    }

    private static void Watch(Process parent, EventWaitHandle ready, EventWaitHandle stop, Snapshot original)
    {
        var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
        var applied = false;
        var changed = false;
        try
        {
            while (!parent.HasExited && !stop.WaitOne(0))
            {
                var taskbars = FindTaskbars();
                if (taskbars.Count > 0)
                {
                    changed = true;
                    foreach (var taskbar in taskbars)
                        original.Visibility.TryAdd((long)taskbar, IsWindowVisible(taskbar));
                    var state = ReadState(taskbars[0]);
                    if ((state & AutoHide) == 0)
                        WriteState(taskbars[0], state | AutoHide);

                    var visible = false;
                    foreach (var taskbar in taskbars)
                    {
                        if (!IsWindowVisible(taskbar))
                            continue;
                        visible = true;
                        ShowWindowAsync(taskbar, Hide);
                    }
                    if (!applied && !visible && (state & AutoHide) != 0)
                    {
                        applied = true;
                        ready.Set();
                    }
                }

                if (!applied && Stopwatch.GetTimestamp() >= deadline)
                    return;
                stop.WaitOne(90);
            }
        }
        finally
        {
            if (changed)
                Restore(original);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _stop.Set();
        if (!_watchdog.WaitForExit(1600) || !OriginalIsRestored())
            Restore(_original);
        _watchdog.Dispose();
        _ready.Dispose();
        _stop.Dispose();
    }

    private bool OriginalIsRestored()
    {
        var taskbars = FindTaskbars();
        return taskbars.Count > 0 && ReadState(taskbars[0]) == _original.State &&
            taskbars.All(taskbar => IsWindowVisible(taskbar) == _original.WasVisible(taskbar));
    }

    private static void Restore(Snapshot original)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var taskbars = FindTaskbars();
            if (taskbars.Count > 0)
            {
                if (ReadState(taskbars[0]) != original.State)
                    WriteState(taskbars[0], original.State);
                foreach (var taskbar in taskbars)
                {
                    var visibility = original.WasVisible(taskbar);
                    if (IsWindowVisible(taskbar) != visibility)
                        ShowWindowAsync(taskbar, visibility ? ShowWithoutActivation : Hide);
                }
                return;
            }
            Thread.Sleep(120);
        }
    }

    private static string EventName(string token, string purpose) => $@"Local\IrisDock.Taskbar.{token}.{purpose}";

    private static IReadOnlyList<nint> FindTaskbars()
    {
        var shell = GetShellWindow();
        GetWindowThreadProcessId(shell, out var shellProcess);
        var primary = FindWindowEx(0, 0, "Shell_TrayWnd", null);
        if (primary == 0 || shellProcess == 0 ||
            GetWindowThreadProcessId(primary, out var primaryProcess) == 0 || primaryProcess != shellProcess)
            return [];

        var taskbars = new List<nint> { primary };
        for (var secondary = FindWindowEx(0, 0, "Shell_SecondaryTrayWnd", null);
            secondary != 0;
            secondary = FindWindowEx(0, secondary, "Shell_SecondaryTrayWnd", null))
        {
            if (GetWindowThreadProcessId(secondary, out var process) != 0 && process == shellProcess)
                taskbars.Add(secondary);
        }
        return taskbars;
    }

    private static uint ReadState(nint taskbar)
    {
        var data = NewData(taskbar);
        return (uint)SHAppBarMessage(GetState, ref data) & StateMask;
    }

    private static void WriteState(nint taskbar, uint state)
    {
        var data = NewData(taskbar);
        data.Parameter = (nint)state;
        SHAppBarMessage(SetState, ref data);
    }

    private static AppBarData NewData(nint window) => new()
    {
        Size = (uint)Marshal.SizeOf<AppBarData>(),
        Window = window,
    };

    private readonly record struct Snapshot(uint State, Dictionary<long, bool> Visibility)
    {
        public bool WasVisible(nint window) => Visibility.GetValueOrDefault((long)window, true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Window;
        public uint Callback, Edge;
        public DesktopWindows.NativeRect Bounds;
        public nint Parameter;
    }

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out DesktopWindows.NativeRect bounds);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);
}

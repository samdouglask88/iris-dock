using System.Runtime.InteropServices;

namespace Iris.Dock;

internal sealed class MinimizeEvents : IDisposable
{
    private const uint MinimizeStart = 0x0016;
    private const uint MinimizeEnd = 0x0017;
    private const uint Foreground = 3, LocationChanged = 0x800B;
    private const uint SkipOwnProcess = 2;
    private readonly EventCallback _callback;
    private nint _hook;
    private nint _foregroundHook;
    private nint _locationHook;

    public MinimizeEvents(Action<nint, bool> changed, Action<nint> foregroundChanged)
    {
        _callback = (_, kind, window, objectId, childId, _, _) =>
        {
            if (window == 0 || objectId != 0 || childId != 0)
                return;
            if (kind == Foreground)
                foregroundChanged(window);
            else if (kind == LocationChanged)
            {
                if (window == DesktopWindows.Foreground) foregroundChanged(window);
            }
            else changed(window, kind == MinimizeStart);
        };
        _hook = SetWinEventHook(MinimizeStart, MinimizeEnd, 0, _callback, 0, 0, SkipOwnProcess);
        _foregroundHook = SetWinEventHook(Foreground, Foreground, 0, _callback, 0, 0, SkipOwnProcess);
        _locationHook = SetWinEventHook(LocationChanged, LocationChanged, 0, _callback, 0, 0, SkipOwnProcess);
    }

    public void Dispose()
    {
        if (_hook != 0)
            UnhookWinEvent(_hook);
        if (_foregroundHook != 0)
            UnhookWinEvent(_foregroundHook);
        if (_locationHook != 0) UnhookWinEvent(_locationHook);
        _locationHook = 0;
        _hook = 0;
        _foregroundHook = 0;
        GC.KeepAlive(_callback);
    }

    private delegate void EventCallback(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint timestamp);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, EventCallback callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);
}

using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Iris.Dock;

internal enum SearchShortcut { None, CtrlAltSpace, CtrlShiftSpace }

internal sealed class SearchHotKey(Action invoked) : IDisposable
{
    private const int HotKeyMessage = 0x0312;
    private HwndSource? _window;
    private SearchShortcut _registered;

    internal bool TrySet(SearchShortcut shortcut)
    {
        if (shortcut == _registered)
            return true;

        if (shortcut != SearchShortcut.None)
        {
            const uint noRepeat = 0x4000, control = 2, alt = 1, shift = 4, space = 0x20;
            _window ??= CreateWindow();
            var modifiers = noRepeat | control | (shortcut == SearchShortcut.CtrlAltSpace ? alt : shift);
            if (!RegisterHotKey(_window.Handle, (int)shortcut, modifiers, space))
                return false;
        }

        if (_registered != SearchShortcut.None && _window is not null)
            UnregisterHotKey(_window.Handle, (int)_registered);
        _registered = shortcut;
        return true;
    }

    private HwndSource CreateWindow()
    {
        var window = new HwndSource(new HwndSourceParameters("IrisDock.SearchHotKey") { ParentWindow = new IntPtr(-3) });
        window.AddHook(OnMessage);
        return window;
    }

    private nint OnMessage(nint handle, int message, nint key, nint data, ref bool handled)
    {
        if (message == HotKeyMessage && key == (int)_registered && _registered != SearchShortcut.None)
        {
            handled = true;
            invoked();
        }
        return 0;
    }

    public void Dispose()
    {
        TrySet(SearchShortcut.None);
        _window?.Dispose();
        _window = null;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);
}

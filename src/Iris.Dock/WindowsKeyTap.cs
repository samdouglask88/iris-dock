using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Iris.Dock;

internal sealed class WindowsKeyTap : IDisposable
{
    private const int LeftWin = 0x5B, RightWin = 0x5C;
    private const ushort MenuMask = 0xE8;
    private readonly Callback _callback;
    private nint _hook;
    private int _pressed;
    private bool _alone;
    private nint _origin;

    public WindowsKeyTap(Dispatcher dispatcher, Func<bool> enabled, Action<nint> tapped)
    {
        _callback = (code, message, data) =>
        {
            if (code == 0)
            {
                var key = Marshal.ReadInt32(data);
                var up = (Marshal.ReadInt32(data, 8) & 0x80) != 0;
                if (key is LeftWin or RightWin)
                {
                    var bit = key == LeftWin ? 1 : 2;
                    if (!up)
                    {
                        if ((_pressed & bit) == 0)
                        {
                            _alone = _pressed == 0 && GetAsyncKeyState(0x10) >= 0 &&
                                GetAsyncKeyState(0x11) >= 0 && GetAsyncKeyState(0x12) >= 0;
                            _origin = DesktopWindows.Foreground;
                        }
                        _pressed |= bit;
                    }
                    else if ((_pressed & bit) != 0)
                    {
                        _pressed &= ~bit;
                        if (_pressed == 0 && _alone && enabled())
                        {
                            var origin = _origin;
                            dispatcher.BeginInvoke(DispatcherPriority.Background, () => tapped(origin));
                            if (CompleteWithoutStart((ushort)key))
                                return 1;
                        }
                    }
                }
                else if (_pressed != 0 && !up)
                    _alone = false;
            }

            // The native Windows-key combinations keep their original input.
            return CallNextHookEx(_hook, code, message, data);
        };
        _hook = SetWindowsHookEx(13, _callback, GetModuleHandle(null), 0);
    }

    private static bool CompleteWithoutStart(ushort windowsKey)
    {
        const uint Extended = 1, KeyUp = 2;
        // An unassigned key cancels Explorer's lone-Win action. Replay the release
        // in the same input batch so Windows never retains a held Win modifier.
        Input[] inputs = [Keyboard(MenuMask, 0), Keyboard(MenuMask, KeyUp), Keyboard(windowsKey, Extended | KeyUp)];
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    private static Input Keyboard(ushort key, uint flags) =>
        new() { Type = 1, Data = new() { Key = new() { VirtualKey = key, Flags = flags } } };

    public void Dispose()
    {
        if (_hook != 0)
            UnhookWindowsHookEx(_hook);
        _hook = 0;
        GC.KeepAlive(_callback);
    }

    private delegate nint Callback(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Key;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort VirtualKey, Scan; public uint Flags, Time; public nuint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public nuint Extra; }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static extern nint SetWindowsHookEx(int kind, Callback callback, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static extern nint GetModuleHandle(string? name);
}

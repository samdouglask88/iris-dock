using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Iris.Dock;

internal sealed class WorkAreaReservation : IDisposable
{
    private const uint Add = 0, Remove = 1, QueryPosition = 2, SetPosition = 3;
    private const uint BottomEdge = 3;
    private readonly HwndSource _host;
    private readonly uint _callbackMessage = RegisterWindowMessage("Iris.Dock.AppBar");
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private bool _scheduled;
    private bool _active;
    private bool _disposed;

    public WorkAreaReservation()
    {
        _host = new HwndSource(new HwndSourceParameters("Íris · faixa de trabalho")
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x08000080,
            Width = 1, Height = 1,
        });
        _host.AddHook(OnMessage);
    }

    public Rect Bounds { get; private set; } = Rect.Empty;
    public Rect MonitorBounds { get; set; }
    public int HeightPixels { get; set; }
    public event Action? Changed;
    public event Action<bool>? FullScreenChanged;

    public bool Start()
    {
        var data = NewData();
        data.CallbackMessage = _callbackMessage;
        _active = _callbackMessage != 0 && SHAppBarMessage(Add, ref data) != 0;
        if (_active)
            Reposition();
        return _active && !Bounds.IsEmpty;
    }

    public void Reposition()
    {
        if (!_active || MonitorBounds.IsEmpty)
            return;

        var data = NewData();
        data.Edge = BottomEdge;
        data.Bounds = new DesktopWindows.NativeRect
        {
            Left = (int)MonitorBounds.Left, Top = (int)MonitorBounds.Top,
            Right = (int)MonitorBounds.Right, Bottom = (int)MonitorBounds.Bottom,
        };
        SHAppBarMessage(QueryPosition, ref data);
        data.Bounds.Top = data.Bounds.Bottom - HeightPixels;
        if (data.Bounds.ToRect() == Bounds)
            return;

        if (SHAppBarMessage(SetPosition, ref data) == 0)
            return;

        var bounds = data.Bounds.ToRect();
        if (bounds.IsEmpty)
            return;

        Bounds = bounds;
        SetWindowPos(_host.Handle, 0, (int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height, 0x14);
        Changed?.Invoke();
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == _taskbarCreated && _active)
        {
            Bounds = Rect.Empty;
            Start();
        }
        else if (message == _callbackMessage && wParam == 1 && !_scheduled)
        {
            _scheduled = true;
            _host.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _scheduled = false;
                if (!_disposed)
                    Reposition();
            });
        }
        else if (message == _callbackMessage && wParam == 2)
        {
            FullScreenChanged?.Invoke(lParam != 0);
        }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_active)
        {
            _active = false;
            var data = NewData();
            SHAppBarMessage(Remove, ref data);
        }
        _host.Dispose();
    }

    private AppBarData NewData() => new()
    {
        Size = (uint)Marshal.SizeOf<AppBarData>(),
        Window = _host.Handle,
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Window;
        public uint CallbackMessage, Edge;
        public DesktopWindows.NativeRect Bounds;
        public nint Parameter;
    }

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}

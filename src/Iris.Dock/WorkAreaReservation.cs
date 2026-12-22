using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Iris.Dock;

internal enum ReservationEdge : uint { Top = 1, Bottom = 3 }

internal sealed class WorkAreaReservation : IDisposable
{
    private const uint Add = 0, Remove = 1, QueryPosition = 2, SetPosition = 3;
    private readonly ReservationEdge _edge;
    private readonly HwndSource _host;
    private readonly bool _ownsHost;
    private readonly nint _handle;
    private readonly uint _callbackMessage = RegisterWindowMessage("Iris.Dock.AppBar");
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private bool _scheduled;
    private bool _active;
    private bool _disposed;
    private Rect _hostMonitor = Rect.Empty;

    public WorkAreaReservation(ReservationEdge edge = ReservationEdge.Bottom, HwndSource? host = null)
    {
        _edge = edge;
        _ownsHost = host is null;
        _host = host ?? new HwndSource(new HwndSourceParameters("Íris · faixa de trabalho")
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x08000080,
            Width = 1, Height = 1,
        });
        _handle = _host.Handle;
        _host.AddHook(OnMessage);
    }

    public Rect Bounds { get; private set; } = Rect.Empty;
    public Rect MonitorBounds { get; set; }
    public int HeightPixels { get; set; }
    public event Action? Changed;
    public event Action<bool>? FullScreenChanged;

    public bool Start()
    {
        if (MonitorBounds.IsEmpty)
            return false;

        // The shell associates a new AppBar with its HWND's current monitor.
        // Move the hidden reservation host before asking Explorer for a slot.
        PlaceHostOnMonitor();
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

        if (_hostMonitor != MonitorBounds)
            PlaceHostOnMonitor();
        var data = NewData();
        data.Edge = (uint)_edge;
        data.Bounds = new DesktopWindows.NativeRect
        {
            Left = (int)MonitorBounds.Left, Top = (int)MonitorBounds.Top,
            Right = (int)MonitorBounds.Right,
            Bottom = _edge == ReservationEdge.Top ? (int)MonitorBounds.Top + HeightPixels : (int)MonitorBounds.Bottom,
        };
        SHAppBarMessage(QueryPosition, ref data);
        if (_edge == ReservationEdge.Top)
            data.Bounds.Bottom = data.Bounds.Top + HeightPixels;
        else
            data.Bounds.Top = data.Bounds.Bottom - HeightPixels;
        if (data.Bounds.ToRect() == Bounds)
            return;

        if (SHAppBarMessage(SetPosition, ref data) == 0)
            return;

        var bounds = data.Bounds.ToRect();
        if (bounds.IsEmpty)
            return;

        Bounds = bounds;
        if (_ownsHost)
            SetWindowPos(_handle, 0, (int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height, 0x14);
        Changed?.Invoke();
    }

    private void PlaceHostOnMonitor()
    {
        _hostMonitor = MonitorBounds;
        DisplayMonitor.MoveWindow(_handle, (int)MonitorBounds.Left, (int)MonitorBounds.Top);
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
        _host.RemoveHook(OnMessage);
        if (_ownsHost)
            _host.Dispose();
    }

    private AppBarData NewData() => new()
    {
        Size = (uint)Marshal.SizeOf<AppBarData>(),
        Window = _handle,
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

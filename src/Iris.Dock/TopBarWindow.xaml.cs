using System.ComponentModel;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Iris.Dock;

public partial class TopBarWindow : Window
{
    private const double BarHeight = 26;
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
    private readonly DockSession _session;
    private readonly DockWindow _dock;
    private readonly DispatcherTimer _status = new() { Interval = TimeSpan.FromSeconds(2) };
    private DisplayMonitor _monitor;
    private WorkAreaReservation? _reservation;
    private DateTime _month;
    private bool _closed;
    private long _retryReservationAt;
    internal bool SuppressedByFullScreen { get; private set; }

    internal TopBarWindow(DockSession session, DockWindow dock, DisplayMonitor monitor)
    {
        _session = session;
        _dock = dock;
        _monitor = monitor;
        InitializeComponent();
        Height = BarHeight;
        AddHoverMotion(IrisButton, IrisGlyph);
        AddHoverMotion(WindowsButton, WindowsGlyph);
        AddHoverMotion(SearchButton, SearchGlyph);
        AddHoverMotion(NetworkButton, NetworkGlyph);
        AddHoverMotion(VolumeButton, VolumeGlyph);
        AddHoverMotion(ControlsButton, ControlsGlyph);
        AddHoverMotion(ClockButton, ClockText, intensity: .45);
        _status.Tick += (_, _) => UpdateStatus();
        SizeChanged += (_, _) =>
        {
            var compact = ActualWidth < 850;
            var detail = compact ? Visibility.Collapsed : Visibility.Visible;
            WindowsLabel.Visibility = SearchLabel.Visibility = NetworkLabel.Visibility = ControlsLabel.Visibility = detail;
            ForegroundApp.MaxWidth = compact ? Math.Max(50, ActualWidth / 4) : 240;
            UpdateClock();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RefreshReservation);
    }

    internal void UpdateMonitor(DisplayMonitor monitor, string title, bool fullScreen)
    {
        var moved = _monitor.Bounds != monitor.Bounds || _monitor.Handle != monitor.Handle;
        _monitor = monitor;
        SuppressedByFullScreen = fullScreen;
        ForegroundApp.Text = title;
        if (moved && _reservation is not null)
            RefreshReservation();

        if (fullScreen)
        {
            if (IsVisible)
            {
                ClosePopups();
                Hide();
                _status.Stop();
            }
            return;
        }

        if (IsVisible)
        {
            PositionBar();
            return;
        }

        if (_reservation is null && !ReserveTop())
            return;

        UpdateStatus();
        Show();
        PositionBar();
        if (SystemParameters.ClientAreaAnimation)
            BeginAnimation(OpacityProperty, new DoubleAnimation(.35, 1, TimeSpan.FromMilliseconds(130))
            {
                FillBehavior = FillBehavior.Stop,
            });
        _status.Start();
    }

    private void AddHoverMotion(ButtonBase button, FrameworkElement glyph, double intensity = 1)
    {
        var scale = new ScaleTransform();
        var lift = new TranslateTransform();
        glyph.RenderTransformOrigin = new Point(.5, .5);
        glyph.RenderTransform = new TransformGroup { Children = { scale, lift } };

        button.MouseEnter += (_, _) => Animate(true);
        button.MouseLeave += (_, _) => Animate(false);

        void Animate(bool over)
        {
            var duration = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 140 : 0);
            var growth = over && SystemParameters.ClientAreaAnimation
                ? Math.Min(.26, _session.Preferences.Magnification / 250.0) * intensity : 0;
            var animation = new DoubleAnimation(1 + growth, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
            lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4 * growth, duration));
        }
    }

    private bool ReserveTop()
    {
        if (Environment.TickCount64 < _retryReservationAt)
            return false;

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        DisplayMonitor.MoveWindow(hwnd, (int)_monitor.Bounds.Left, (int)_monitor.Bounds.Top);
        if (HwndSource.FromHwnd(hwnd) is not { } source)
            return false;
        var reservation = new WorkAreaReservation(ReservationEdge.Top, source)
        {
            MonitorBounds = _monitor.Bounds,
            HeightPixels = BarHeightPixels,
        };
        _reservation = reservation;
        reservation.Changed += PositionBar;
        reservation.FullScreenChanged += _ => _session.QueueTopBarRefresh();
        if (reservation.Start())
            return true;

        reservation.Dispose();
        _reservation = null;
        _retryReservationAt = Environment.TickCount64 + 2000;
        return false;
    }

    private int BarHeightPixels => (int)Math.Ceiling(BarHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);

    private void RefreshReservation()
    {
        if (_closed || _reservation is not { } reservation)
            return;
        reservation.MonitorBounds = _monitor.Bounds;
        reservation.HeightPixels = BarHeightPixels;
        reservation.Reposition();
        PositionBar();
    }

    private void PositionBar()
    {
        if (_closed || _reservation is not { Bounds.IsEmpty: false } reservation)
            return;
        var bounds = reservation.Bounds;
        var workTop = _monitor.WorkArea.Top;
        // When Explorer shifts an AppBar after a reservation changes on
        // another display, keep the visible bar inside the actual reserved band.
        if (bounds.Bottom > workTop && workTop - _monitor.Bounds.Top >= bounds.Height)
            bounds.Offset(0, workTop - bounds.Bottom);
        var dpi = VisualTreeHelper.GetDpi(this);
        Width = bounds.Width / dpi.DpiScaleX;
        Height = bounds.Height / dpi.DpiScaleY;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (DesktopWindows.VisualBounds(hwnd) != bounds)
            DisplayMonitor.PlaceWindow(hwnd, bounds);
    }

    internal (Point Anchor, Rect WorkArea) PopupPlacement(FrameworkElement button) =>
        (button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight)), _monitor.WorkArea);

    private void OnApps(object sender, RoutedEventArgs e) =>
        _session.ToggleLauncher(_dock, new TopBarAnchor(this, (FrameworkElement)sender, PreferControls: false));

    private void OnControls(object sender, RoutedEventArgs e) =>
        _session.ToggleLauncher(_dock, new TopBarAnchor(this, (FrameworkElement)sender, PreferControls: true));

    private void OnWindows(object sender, RoutedEventArgs e) => _dock.ShowWindowsAt(WindowsButton);

    private void UpdateStatus()
    {
        UpdateClock();
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        var charge = power.BatteryChargeStatus;
        var hasBattery = charge != System.Windows.Forms.BatteryChargeStatus.Unknown &&
            (charge & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0 && power.BatteryLifePercent >= 0;
        Battery.Visibility = hasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (hasBattery)
        {
            BatteryLevel.Text = $"{Math.Round(power.BatteryLifePercent * 100):0}%";
            Battery.ToolTip = $"Bateria · {BatteryLevel.Text}";
        }

        NetworkInterfaceType? network = null;
        try
        {
            var active = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or
                        NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT);
            network = active.OrderByDescending(adapter => adapter.GetIPProperties().GatewayAddresses.Count > 0)
                .FirstOrDefault()?.NetworkInterfaceType;
        }
        catch (NetworkInformationException) { }
        var label = network is null ? "Rede" : network == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
        NetworkLabel.Text = label;
        NetworkGlyph.Text = network is null ? "\uE894" : network == NetworkInterfaceType.Wireless80211 ? "\uE701" : "\uE839";
        NetworkButton.ToolTip = network is null ? "Sem conexão detectada" : label + " conectada";
        AutomationProperties.SetHelpText(NetworkButton, (string)NetworkButton.ToolTip);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString(ActualWidth < 730 ? "HH:mm" : "ddd, dd MMM  HH:mm", Portuguese);
        ClockButton.ToolTip = now.ToString("f", Portuguese);
    }

    private void OnClock(object sender, RoutedEventArgs e)
    {
        if (ClockButton.IsChecked != true)
        {
            CalendarPopup.IsOpen = false;
            return;
        }
        _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        DrawCalendar();
        CalendarPopup.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (CalendarPopup.IsOpen)
                MonthBack.Focus();
        });
    }

    private void OnMonthBack(object sender, RoutedEventArgs e) { _month = _month.AddMonths(-1); DrawCalendar(); }
    private void OnMonthNext(object sender, RoutedEventArgs e) { _month = _month.AddMonths(1); DrawCalendar(); }
    private void OnCalendarClosed(object? sender, EventArgs e) => ClockButton.IsChecked = false;

    private void OnCalendarKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CalendarPopup.IsOpen = false;
        }
    }

    private void DrawCalendar()
    {
        MonthTitle.Text = _month.ToString("MMMM 'de' yyyy", Portuguese);
        var offset = ((int)_month.DayOfWeek + 6) % 7;
        var days = Enumerable.Repeat(new CalendarDay("", false), offset).Concat(
            Enumerable.Range(1, DateTime.DaysInMonth(_month.Year, _month.Month))
                .Select(day => new CalendarDay(day.ToString(Portuguese), _month.AddDays(day - 1) == DateTime.Today)));
        Days.ItemsSource = days.ToArray();
    }

    private void ClosePopups()
    {
        CalendarPopup.IsOpen = false;
        _dock.CloseMenuAt(WindowsButton);
        _session.CloseLauncherAt(this);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closed = true;
        _status.Stop();
        ClosePopups();
        _reservation?.Dispose();
        base.OnClosing(e);
    }

    private sealed record CalendarDay(string Number, bool Today);
}

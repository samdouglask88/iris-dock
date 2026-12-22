using System.ComponentModel;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
    private DisplayMonitor _monitor;
    private WorkAreaReservation? _reservation;
    private DateTime _month;
    private DateTime _selectedDate;
    private CalendarView _calendarView;
    private int _firstYear;
    private long _clockDismissedAt = long.MinValue / 2;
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
        SizeChanged += (_, _) =>
        {
            var compact = ActualWidth < 850;
            var detail = compact ? Visibility.Collapsed : Visibility.Visible;
            WindowsLabel.Visibility = SearchLabel.Visibility = NetworkLabel.Visibility = ControlsLabel.Visibility = detail;
            ForegroundApp.MaxWidth = compact ? Math.Max(50, ActualWidth / 4) : 240;
            UpdateClock();
        };
        PreviewKeyDown += OnCalendarKey;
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

        Show();
        PositionBar();
        if (SystemParameters.ClientAreaAnimation)
            BeginAnimation(OpacityProperty, new DoubleAnimation(.35, 1, TimeSpan.FromMilliseconds(130))
            {
                FillBehavior = FillBehavior.Stop,
            });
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
        DesktopWindows.MarkAsToolWindow(hwnd);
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
        _session.ToggleLauncher(_dock, new TopBarAnchor(this, (FrameworkElement)sender, LauncherSection.Apps));

    private void OnControls(object sender, RoutedEventArgs e) =>
        _session.ToggleLauncher(_dock, new TopBarAnchor(this, (FrameworkElement)sender,
            sender == NetworkButton ? LauncherSection.Network :
            sender == VolumeButton ? LauncherSection.Audio : LauncherSection.Controls));

    private void OnWindows(object sender, RoutedEventArgs e) => _dock.ShowWindowsAt(WindowsButton);

    internal void UpdateStatus(string networkLabel, string networkGlyph, string networkStatus,
        bool hasBattery, float batteryPercent)
    {
        UpdateClock();
        Battery.Visibility = hasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (hasBattery)
        {
            BatteryLevel.Text = $"{Math.Round(batteryPercent * 100):0}%";
            Battery.ToolTip = $"Bateria · {BatteryLevel.Text}";
        }

        NetworkLabel.Text = networkLabel;
        NetworkGlyph.Text = networkGlyph;
        NetworkButton.ToolTip = networkStatus;
        AutomationProperties.SetHelpText(NetworkButton, networkStatus);
    }

    internal static (string Label, string Glyph, string Status) ReadNetworkStatus()
    {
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
        var glyph = network is null ? "\uE894" : network == NetworkInterfaceType.Wireless80211 ? "\uE701" : "\uE839";
        var status = network is null ? "Sem conexão detectada" : label + " conectada";
        return (label, glyph, status);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString(ActualWidth < 730 ? "HH:mm" : "ddd, dd MMM  HH:mm", Portuguese);
        ClockButton.ToolTip = now.ToString("f", Portuguese);
    }

    private void OnClock(object sender, RoutedEventArgs e)
    {
        if (ClockButton.IsChecked != true || Environment.TickCount64 - _clockDismissedAt < 250)
        {
            ClockButton.IsChecked = false;
            CalendarPopup.IsOpen = false;
            return;
        }
        _selectedDate = DateTime.Today;
        _month = _selectedDate.AddDays(1 - _selectedDate.Day);
        ShowCalendarView(CalendarView.Days);
        CalendarPopup.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (CalendarPopup.IsOpen)
                Keyboard.Focus(MonthBack);
        });
    }

    private void OnMonthBack(object sender, RoutedEventArgs e) => NavigateCalendar(-1);
    private void OnMonthNext(object sender, RoutedEventArgs e) => NavigateCalendar(1);

    private void NavigateCalendar(int direction)
    {
        switch (_calendarView)
        {
            case CalendarView.Days:
                _month = _month.AddMonths(direction);
                break;
            case CalendarView.Months:
                _month = _month.AddYears(direction);
                break;
            case CalendarView.Years:
                _firstYear += direction * 12;
                break;
        }
        DrawCalendar();
    }

    private void OnPickMonth(object sender, RoutedEventArgs e) =>
        ShowCalendarView(_calendarView == CalendarView.Months ? CalendarView.Days : CalendarView.Months);

    private void OnPickYear(object sender, RoutedEventArgs e) =>
        ShowCalendarView(_calendarView == CalendarView.Years ? CalendarView.Days : CalendarView.Years);

    private void ShowCalendarView(CalendarView view)
    {
        _calendarView = view;
        if (view == CalendarView.Years)
            _firstYear = (_month.Year - 1) / 12 * 12 + 1;
        DrawCalendar();
    }

    private void OnPeriodChoice(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int value })
            return;
        var choosingYear = _calendarView == CalendarView.Years;
        _month = choosingYear ? new DateTime(value, _month.Month, 1) : new DateTime(_month.Year, value, 1);
        ShowCalendarView(CalendarView.Days);
        (choosingYear ? YearTitle : MonthTitle).Focus();
    }
    private void OnCalendarClosed(object? sender, EventArgs e)
    {
        // Popup mouse capture may dismiss it before the clock receives its click.
        if (Mouse.LeftButton == MouseButtonState.Pressed &&
            new Rect(ClockButton.RenderSize).Contains(Mouse.GetPosition(ClockButton)))
            _clockDismissedAt = Environment.TickCount64;
        ClockButton.IsChecked = false;
    }

    private void OnDaySelected(object sender, SelectionChangedEventArgs e)
    {
        if (Days.SelectedItem is CalendarDay { Date: { } date })
        {
            _selectedDate = date;
            UpdateSelectedDate();
        }
    }

    private void UpdateSelectedDate()
    {
        SelectedDateLabel.Text = _selectedDate.ToString("D", Portuguese);
        SelectedDateLabel.Visibility = Days.SelectedItem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnCalendarKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && CalendarPopup.IsOpen)
        {
            e.Handled = true;
            if (_calendarView != CalendarView.Days)
            {
                var picker = _calendarView == CalendarView.Years ? YearTitle : MonthTitle;
                ShowCalendarView(CalendarView.Days);
                picker.Focus();
                return;
            }
            CalendarPopup.IsOpen = false;
            ClockButton.Focus();
        }
    }

    private void DrawCalendar()
    {
        MonthTitle.Content = _month.ToString("MMMM", Portuguese);
        YearTitle.Content = _month.ToString("yyyy", Portuguese);
        var showingDays = _calendarView == CalendarView.Days;
        CalendarDaysView.Visibility = showingDays ? Visibility.Visible : Visibility.Collapsed;
        PeriodChoices.Visibility = showingDays ? Visibility.Collapsed : Visibility.Visible;
        SetCalendarNavigation();
        if (!showingDays)
        {
            PeriodChoices.ItemsSource = _calendarView == CalendarView.Months
                ? Enumerable.Range(1, 12).Select(month => new CalendarPeriod(month,
                    Portuguese.DateTimeFormat.GetAbbreviatedMonthName(month).TrimEnd('.'),
                    Portuguese.DateTimeFormat.GetMonthName(month), month == _month.Month)).ToArray()
                : Enumerable.Range(_firstYear, Math.Min(12, 10000 - _firstYear)).Select(year =>
                    new CalendarPeriod(year, year.ToString(Portuguese), year.ToString(Portuguese), year == _month.Year)).ToArray();
            return;
        }
        var offset = ((int)_month.DayOfWeek + 6) % 7;
        var days = Enumerable.Repeat(new CalendarDay(null), offset).Concat(
            Enumerable.Range(1, DateTime.DaysInMonth(_month.Year, _month.Month))
                .Select(day => new CalendarDay(_month.AddDays(day - 1))));
        Days.ItemsSource = days.ToArray();
        Days.SelectedValue = _selectedDate;
        UpdateSelectedDate();
    }

    private void SetCalendarNavigation()
    {
        var (back, next) = _calendarView switch
        {
            CalendarView.Months => ("Ano anterior", "Próximo ano"),
            CalendarView.Years => ("Anos anteriores", "Próximos anos"),
            _ => ("Mês anterior", "Próximo mês"),
        };
        AutomationProperties.SetName(MonthBack, back);
        AutomationProperties.SetName(MonthNext, next);
        MonthBack.ToolTip = back;
        MonthNext.ToolTip = next;
        MonthBack.IsEnabled = _calendarView == CalendarView.Years ? _firstYear > 1 :
            _month.Year > 1 || _calendarView == CalendarView.Days && _month.Month > 1;
        MonthNext.IsEnabled = _calendarView == CalendarView.Years ? _firstYear + 12 <= 9999 :
            _month.Year < 9999 || _calendarView == CalendarView.Days && _month.Month < 12;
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
        ClosePopups();
        _reservation?.Dispose();
        base.OnClosing(e);
    }

    private enum CalendarView { Days, Months, Years }

    private sealed record CalendarPeriod(int Value, string Label, string Name, bool Current);

    private sealed record CalendarDay(DateTime? Date)
    {
        public string Number => Date?.Day.ToString(Portuguese) ?? "";
        public string Label => Date?.ToString("D", Portuguese) ?? "";
        public bool Today => Date == DateTime.Today;
        public bool Available => Date is not null;
    }
}

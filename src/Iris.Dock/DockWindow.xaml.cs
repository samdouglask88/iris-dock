using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Iris.Dock;

public partial class DockWindow : Window
{
    private const double ButtonWidth = 58;
    private const double Pitch = 63;
    private const double PlatePadding = 14;
    private const double SwitcherGap = 10;
    private const double ExpansionAtCenter = 19;
    private readonly List<DockButton> _buttons = [];
    private readonly Dictionary<string, long> _launching = [];
    private readonly Dictionary<nint, Rect> _lastBounds = [];
    private readonly Dictionary<nint, (bool Minimize, long Until)> _ownTransitions = [];
    private readonly WindowMotion _windowMotion = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _feedbackTimeout = new() { Interval = TimeSpan.FromSeconds(3) };
    private double PlateWidth => (_buttons.Count - 1) * Pitch + ButtonWidth + 2 * PlatePadding + SwitcherGap;
    private double _pointerX = double.NaN;
    private TimeSpan? _lastFrame;
    private bool _rendering;
    private nint _lastAppForeground;
    private ContextMenu? _menu;
    private MinimizeEvents? _minimizeEvents;
    private WorkAreaReservation? _reservation;
    private DesktopSnapshot _snapshot = new(0, []);
    private int _nextRunningId;

    public DockWindow()
    {
        InitializeComponent();

        foreach (var app in PinnedApp.CreateDefaults())
            AddButton(app);
        AddButton(null);
        DrawFrame(1);

        Loaded += (_, _) =>
        {
            PositionDock();
            RefreshIndicators(DesktopWindows.Capture());
            _minimizeEvents = new MinimizeEvents((handle, minimize) => Dispatcher.BeginInvoke(
                DispatcherPriority.Input, () => OnSystemTransition(handle, minimize)),
                handle => _lastAppForeground = handle);
            _refresh.Start();
        };
        MouseMove += (_, e) =>
        {
            if (SystemParameters.ClientAreaAnimation)
                SetPointer(e.GetPosition(Surface).X);
        };
        MouseLeave += (_, _) => SetPointer(double.NaN);
        PreviewKeyDown += OnDockKeyDown;
        _refresh.Tick += (_, _) => RefreshIndicators(DesktopWindows.Capture());
        _feedbackTimeout.Tick += (_, _) =>
        {
            _feedbackTimeout.Stop();
            Feedback.Visibility = Visibility.Collapsed;
        };
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
    }

    private void PositionDock()
    {
        var workArea = SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bottom = _reservation is { Bounds.IsEmpty: false } reservation
            ? reservation.Bounds.Bottom / dpi.DpiScaleY : workArea.Bottom;
        Width = PlateWidth + 72;
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = bottom - Height - 4;
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => OnSystemParametersChanged(sender, e));
            return;
        }

        if (e.PropertyName == nameof(SystemParameters.WorkArea))
            PositionDock();
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation) && !SystemParameters.ClientAreaAnimation)
            SetPointer(double.NaN);
    }

    private void AddButton(PinnedApp? app, DesktopWindow? running = null)
    {
        var name = app?.Name ?? running?.MainProcess ?? "Janelas";
        var icon = new Border
        {
            Width = 49, Height = 49,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 0, 0),
            RenderTransformOrigin = new Point(.5, 1),
        };

        var scale = new ScaleTransform();
        var lift = new TranslateTransform();
        icon.RenderTransform = new TransformGroup { Children = { scale, lift } };
        var image = new Image
        {
            Width = 40, Height = 40,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        icon.Child = image;
        if (app is null && running is null)
        {
            icon.Child = new TextBlock
            {
                Text = "\uE7C4",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 27, Foreground = Brush("#FFD9EEFD"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var indicator = new Border
        {
            Width = 4, Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = Brush("#FFDDF6FF"),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 1),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        var content = new Grid { ClipToBounds = false };
        content.Children.Add(icon);
        content.Children.Add(indicator);
        var shift = new TranslateTransform();
        var button = new Button
        {
            Width = ButtonWidth, Height = 62,
            Style = (Style)FindResource("DockButton"),
            Content = content,
            RenderTransform = shift,
            ToolTip = name,
        };
        AutomationProperties.SetName(button, name);
        var id = app?.Id ?? (running is null ? "Windows" : $"Running.{++_nextRunningId}");
        AutomationProperties.SetAutomationId(button, "Dock." + id);
        ToolTipService.SetInitialShowDelay(button, 300);
        ToolTipService.SetPlacement(button, PlacementMode.Top);
        Canvas.SetTop(button, 67);
        var visual = new DockButton(app, running?.AppKey, icon, button, indicator, shift, scale, lift);
        button.Click += async (_, _) => await OnButtonClick(visual);
        button.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            OpenMenu(visual, MatchingWindows(visual, DesktopWindows.Capture()), includeCommands: true);
        };
        button.ContextMenu = new ContextMenu();
        Surface.Children.Add(button);
        if (running is null)
            _buttons.Add(visual);
        else
            _buttons.Insert(_buttons.Count - 1, visual);
        if (!visual.IsSwitcher)
            _ = SetShellIcon(image, app, running);
    }

    private static async Task SetShellIcon(Image image, PinnedApp? app, DesktopWindow? running)
    {
        ImageSource? source;
        try { source = await ShellIcons.LoadAsync(app, running).ConfigureAwait(false); }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            source = ShellIcons.DefaultIcon();
        }

        // Fixed slots are created before WPF starts its dispatcher message loop.
        await image.Dispatcher.InvokeAsync(() => image.Source = source);
    }

    private async Task OnButtonClick(DockButton visual)
    {
        var snapshot = DesktopWindows.Capture();
        RefreshIndicators(snapshot);
        var windows = MatchingWindows(visual, snapshot);

        if (visual.IsSwitcher || windows.Count > 1)
        {
            OpenMenu(visual, windows, includeCommands: false);
            return;
        }
        if (windows.Count == 1)
        {
            await ActivateWindow(windows[0], visual, toggle: true);
            return;
        }

        if (visual.App is { } app)
            Launch(app);
    }

    private static IReadOnlyList<DesktopWindow> MatchingWindows(DockButton visual, DesktopSnapshot snapshot) =>
        visual.IsSwitcher ? snapshot.Windows : snapshot.Windows.Where(visual.Matches).ToArray();

    private void Launch(PinnedApp app, bool launchAnother = false)
    {
        if (!launchAnother && _launching.TryGetValue(app.Id, out var until) && Stopwatch.GetTimestamp() < until)
            return;

        try
        {
            app.Launch();
            _launching[app.Id] = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            Notify($"Não foi possível abrir {app.Name}.");
        }
    }

    private async Task ActivateWindow(DesktopWindow window, DockButton? target, bool toggle = false)
    {
        // A native popup can return focus to its owner when it closes.
        await Dispatcher.Yield(DispatcherPriority.Input);
        if (!DesktopWindows.Exists(window.Handle))
        {
            Notify("Essa janela foi fechada.");
            return;
        }

        _windowMotion.Cancel();
        if (toggle && _lastAppForeground == window.Handle && !DesktopWindows.IsMinimized(window.Handle))
        {
            MinimizeWindow(window, target);
            return;
        }

        if (DesktopWindows.IsMinimized(window.Handle) && target is not null &&
            _windowMotion.TryPlay(window.Handle, BoundsFor(window.Handle), IconBounds(target), minimize: false) is { } animation &&
            !await animation)
            return;

        if (DesktopWindows.IsMinimized(window.Handle))
            MarkOwnTransition(window.Handle, minimize: false);
        DesktopWindows.Activate(window.Handle);
        await Task.Delay(140);
        if (DesktopWindows.IsForeground(window.Handle))
            RefreshIndicators(DesktopWindows.Capture());
        else if (DesktopWindows.Exists(window.Handle))
            Notify("O Windows não trouxe essa janela para frente.");
    }

    private void MinimizeWindow(DesktopWindow window, DockButton? target)
    {
        var bounds = DesktopWindows.VisualBounds(window.Handle);
        if (!bounds.IsEmpty)
            _lastBounds[window.Handle] = bounds;
        MarkOwnTransition(window.Handle, minimize: true);
        if (target is not null)
            _windowMotion.TryPlay(window.Handle, bounds, IconBounds(target), minimize: true);
        if (!DesktopWindows.MinimizeWindow(window.Handle))
            _windowMotion.Cancel();
    }

    private Rect BoundsFor(nint handle) =>
        _lastBounds.TryGetValue(handle, out var bounds) ? bounds : DesktopWindows.RestoreBounds(handle);

    private static Rect IconBounds(DockButton button) =>
        PresentationSource.FromVisual(button.Icon) is not null &&
        button.Icon.ActualWidth > 0 && button.Icon.ActualHeight > 0
            ? new Rect(button.Icon.PointToScreen(new Point()), button.Icon.PointToScreen(new Point(
                button.Icon.ActualWidth, button.Icon.ActualHeight))) : Rect.Empty;

    private void MarkOwnTransition(nint handle, bool minimize) =>
        _ownTransitions[handle] = (minimize, Stopwatch.GetTimestamp() + Stopwatch.Frequency);

    private void OnSystemTransition(nint handle, bool minimize)
    {
        if (_ownTransitions.TryGetValue(handle, out var own) && own.Minimize == minimize)
        {
            _ownTransitions.Remove(handle);
            if (Stopwatch.GetTimestamp() <= own.Until)
                return;
        }
        var window = _snapshot.Windows.FirstOrDefault(window => window.Handle == handle);
        if (window is null || FindButton(window) is not { } button)
            return;

        var live = DesktopWindows.VisualBounds(handle);
        var bounds = live.IsEmpty ? BoundsFor(handle) : live;
        _windowMotion.TryPlay(handle, bounds, IconBounds(button), minimize);
    }

    private DockButton? FindButton(DesktopWindow window) => _buttons.FirstOrDefault(button => button.Matches(window));

    private void OpenMenu(DockButton visual, IReadOnlyList<DesktopWindow> windows, bool includeCommands)
    {
        if (_menu is not null)
            _menu.IsOpen = false;

        var menu = new ContextMenu
        {
            PlacementTarget = visual.Button,
            Placement = PlacementMode.Top,
            VerticalOffset = -6,
            MaxHeight = Math.Max(100, SystemParameters.WorkArea.Height - Height),
            MaxWidth = 430,
        };
        _menu = menu;
        foreach (var window in windows)
        {
            var label = window.Title.Length > 84 ? window.Title[..81] + "…" : window.Title;
            var item = new MenuItem { Header = label, ToolTip = window.Title };
            item.Click += async (_, _) => await ActivateWindow(window, FindButton(window) ?? visual);
            menu.Items.Add(item);
        }

        if (includeCommands && windows.FirstOrDefault(window => !DesktopWindows.IsMinimized(window.Handle)) is { } visible)
        {
            menu.Items.Add(new Separator());
            var minimize = new MenuItem { Header = "Minimizar janela" };
            minimize.Click += (_, _) => MinimizeWindow(visible, FindButton(visible) ?? visual);
            menu.Items.Add(minimize);
        }

        if (includeCommands && visual.App is { } app)
        {
            if (windows.Count > 0)
                menu.Items.Add(new Separator());
            var open = new MenuItem { Header = $"Abrir {app.Name}" };
            open.Click += (_, _) => Launch(app, launchAnother: true);
            menu.Items.Add(open);
        }

        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Nenhuma janela aberta", IsEnabled = false });

        if (includeCommands || visual.IsSwitcher)
        {
            menu.Items.Add(new Separator());
            var reserve = new MenuItem
            {
                Header = "Reservar espaço para o dock",
                IsCheckable = true, IsChecked = _reservation is not null,
            };
            reserve.Click += (_, _) => ToggleReservation();
            menu.Items.Add(reserve);
            var taskbar = new MenuItem { Header = "Configurações da barra do Windows" };
            taskbar.Click += (_, _) =>
            {
                try
                {
                    using var settings = Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
                }
                catch (Win32Exception) { Notify("Não foi possível abrir as configurações."); }
            };
            menu.Items.Add(taskbar);
            var exit = new MenuItem { Header = "Fechar Íris Dock" };
            exit.Click += (_, _) => Close();
            menu.Items.Add(exit);
        }

        menu.Closed += (_, _) =>
        {
            if (_menu == menu)
                _menu = null;
        };
        menu.IsOpen = true;
    }

    private void RefreshIndicators(DesktopSnapshot snapshot)
    {
        _snapshot = snapshot;
        var handles = snapshot.Windows.Select(window => window.Handle).ToHashSet();
        foreach (var handle in _lastBounds.Keys.Where(handle => !handles.Contains(handle)).ToArray())
            _lastBounds.Remove(handle);
        foreach (var handle in _ownTransitions.Keys.Where(handle => _ownTransitions[handle].Until < Stopwatch.GetTimestamp()).ToArray())
            _ownTransitions.Remove(handle);
        foreach (var window in snapshot.Windows)
        {
            var bounds = DesktopWindows.VisualBounds(window.Handle);
            if (!bounds.IsEmpty)
                _lastBounds[window.Handle] = bounds;
        }

        if (_menu is not { IsOpen: true })
            SyncRunningApps(snapshot);
        if (snapshot.Windows.Any(window => window.Handle == snapshot.Foreground))
            _lastAppForeground = snapshot.Foreground;
        else if (!snapshot.Windows.Any(window => window.Handle == _lastAppForeground))
            _lastAppForeground = 0;

        foreach (var button in _buttons)
        {
            if (button.IsSwitcher)
                continue;

            var windows = MatchingWindows(button, snapshot);
            var active = windows.Any(window => window.Handle == _lastAppForeground);
            button.Indicator.Width = active ? 17 : 4;
            button.Indicator.Opacity = active ? 1 : windows.Count > 0 ? .65 : 0;
            var status = active ? "Ativo" : windows.Count > 0 ? "Aberto" : "Fechado";
            if (AutomationProperties.GetItemStatus(button.Button) != status)
            {
                AutomationProperties.SetItemStatus(button.Button, status);
                button.Button.ToolTip = $"{AutomationProperties.GetName(button.Button)} · {status}";
            }
            if (windows.Count > 0 && button.App is { } app)
                _launching.Remove(app.Id);
        }
    }

    private void SyncRunningApps(DesktopSnapshot snapshot)
    {
        var applications = snapshot.Windows
            .Where(window => !_buttons.Any(button => button.App?.Matches(window) == true))
            .DistinctBy(window => window.AppKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(window => window.AppKey, StringComparer.OrdinalIgnoreCase);
        var capacity = Math.Max(5, (int)((SystemParameters.WorkArea.Width - 110) / Pitch));
        var changed = false;
        foreach (var removed in _buttons.Where(button => button.RunningKey is { } key && !applications.ContainsKey(key)).ToArray())
        {
            Surface.Children.Remove(removed.Button);
            _buttons.Remove(removed);
            changed = true;
        }
        foreach (var window in applications.Values)
        {
            if (_buttons.Count >= capacity)
                break;
            if (_buttons.Any(button => button.Matches(window)))
                continue;
            AddButton(null, window);
            changed = true;
        }
        if (changed)
        {
            PositionDock();
            DrawFrame(1);
        }
    }

    private void ToggleReservation()
    {
        if (_reservation is { } current)
        {
            current.Dispose();
            _reservation = null;
            Topmost = true;
            PositionDock();
            return;
        }

        var reservation = new WorkAreaReservation
        {
            HeightPixels = (int)Math.Ceiling(82 * VisualTreeHelper.GetDpi(this).DpiScaleY),
        };
        _reservation = reservation;
        reservation.Changed += PositionDock;
        reservation.FullScreenChanged += fullScreen => Topmost = !fullScreen;
        if (!reservation.Start())
        {
            reservation.Dispose();
            _reservation = null;
            Notify("Não foi possível reservar espaço para o dock.");
        }
        PositionDock();
    }

    private void OnDockKeyDown(object sender, KeyEventArgs e)
    {
        var index = _buttons.FindIndex(button => button.Button.IsKeyboardFocusWithin);
        if (index < 0)
            return;

        var target = e.Key switch
        {
            Key.Left => (index + _buttons.Count - 1) % _buttons.Count,
            Key.Right => (index + 1) % _buttons.Count,
            Key.Home => 0,
            Key.End => _buttons.Count - 1,
            _ => -1,
        };
        if (target >= 0)
        {
            _buttons[target].Button.Focus();
            e.Handled = true;
        }
    }

    private void Notify(string message)
    {
        FeedbackText.Text = message;
        Feedback.Visibility = Visibility.Visible;
        Feedback.Measure(new Size(Width, Height));
        Canvas.SetLeft(Feedback, (Width - Feedback.DesiredSize.Width) / 2);
        _feedbackTimeout.Stop();
        _feedbackTimeout.Start();
    }

    private void SetPointer(double x)
    {
        _pointerX = x;
        if (!SystemParameters.ClientAreaAnimation)
        {
            DrawFrame(1);
            StopRendering();
            return;
        }
        if (_rendering)
            return;

        _rendering = true;
        _lastFrame = null;
        CompositionTarget.Rendering += OnRender;
    }

    private void OnRender(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame)
            return;
        var elapsed = _lastFrame is { } previous ? (frame.RenderingTime - previous).TotalSeconds : 1.0 / 60;
        _lastFrame = frame.RenderingTime;
        var fraction = 1 - Math.Exp(-18 * Math.Clamp(elapsed, 0, .05));
        if (!DrawFrame(fraction))
            StopRendering();
    }

    private double BaseLeft(int index) =>
        (Width - PlateWidth) / 2 + PlatePadding + index * Pitch +
        (index == _buttons.Count - 1 ? SwitcherGap : 0);

    private bool DrawFrame(double fraction)
    {
        var tracking = !double.IsNaN(_pointerX) && SystemParameters.ClientAreaAnimation;
        var moving = false;
        var extraWidth = 0.0;
        for (var index = 0; index < _buttons.Count; index++)
        {
            var button = _buttons[index];
            var center = BaseLeft(index) + ButtonWidth / 2;
            var distance = (_pointerX - center) / 66;
            var target = tracking ? Math.Exp(-distance * distance) : 0;
            var next = button.Weight + (target - button.Weight) * fraction;
            if (Math.Abs(target - next) < .002)
                next = target;
            moving |= next != target;
            button.Weight = next;
            extraWidth += next * ExpansionAtCenter;
        }

        Plate.Width = PlateWidth + extraWidth;
        Canvas.SetLeft(Plate, (Width - Plate.Width) / 2);
        var shift = -extraWidth / 2;
        for (var index = 0; index < _buttons.Count; index++)
        {
            var button = _buttons[index];
            var extra = button.Weight * ExpansionAtCenter;
            Canvas.SetLeft(button.Button, BaseLeft(index));
            button.Shift.X = shift + extra / 2;
            button.Scale.ScaleX = button.Scale.ScaleY = 1 + .38 * button.Weight;
            button.Lift.Y = -5.5 * button.Weight;
            shift += extra;
        }
        return moving;
    }

    private void StopRendering()
    {
        CompositionTarget.Rendering -= OnRender;
        _rendering = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _refresh.Stop();
        _feedbackTimeout.Stop();
        _minimizeEvents?.Dispose();
        _windowMotion.Dispose();
        _reservation?.Dispose();
        StopRendering();
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        base.OnClosed(e);
    }

    private static Color ColorOf(string rgb) => (Color)ColorConverter.ConvertFromString(rgb);
    private static Brush Brush(string rgb) => new SolidColorBrush(ColorOf(rgb));

    private sealed record DockButton(PinnedApp? App, string? RunningKey, Border Icon, Button Button, Border Indicator,
        TranslateTransform Shift, ScaleTransform Scale, TranslateTransform Lift)
    {
        public double Weight { get; set; }
        public bool IsSwitcher => App is null && RunningKey is null;
        public bool Matches(DesktopWindow window) =>
            App?.Matches(window) ?? (RunningKey is not null && StringComparer.OrdinalIgnoreCase.Equals(RunningKey, window.AppKey));
    }
}

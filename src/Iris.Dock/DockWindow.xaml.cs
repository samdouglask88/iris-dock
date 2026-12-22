using System.ComponentModel;
using System.Diagnostics;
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

public partial class DockWindow : Window
{
    private double ButtonWidth => _session.Preferences.IconSize + 10;
    private double Pitch => ButtonWidth + _session.Preferences.Spacing;
    private const double PlatePadding = 10;
    private const double GroupGap = 10;
    private double ExpansionAtCenter => _session.Preferences.IconSize * _session.Preferences.Magnification / 100.0 + 3;
    private double ReservedHeight => _session.Preferences.IconSize + 27;
    private readonly DockSession _session;
    private DisplayMonitor _monitor;
    private readonly List<DockButton> _buttons = [];
    private readonly Dictionary<string, long> _launching = [];
    private readonly Dictionary<nint, Rect> _lastBounds = [];
    private readonly Dictionary<nint, (bool Minimize, long Until)> _ownTransitions = [];
    private readonly WindowMotion _windowMotion = new();
    private readonly DispatcherTimer _feedbackTimeout = new() { Interval = TimeSpan.FromSeconds(3) };
    private double PlateWidth => (_buttons.Count - 1) * Pitch + ButtonWidth + 2 * PlatePadding + GapsBefore(_buttons.Count);
    private double _pointerX = double.NaN;
    private TimeSpan? _lastFrame;
    private bool _rendering;
    private ContextMenu? _menu;
    private WorkAreaReservation? _reservation;
    private bool _replacementReservedSpace;
    private bool _sessionClosing;
    private double _trayTop = double.PositiveInfinity;
    private DesktopSnapshot _snapshot = new(0, []);
    private int _nextRunningId;

    internal DockWindow(DockSession session, DisplayMonitor monitor)
    {
        _session = session;
        _monitor = monitor;
        InitializeComponent();

        AddButton(null, control: DockControl.Start);
        foreach (var app in PinnedApp.CreateDefaults())
            AddButton(app);
        AddButton(null, control: DockControl.Windows);
        AddButton(null, control: DockControl.Options);
        UpdateAppearance();
        DrawFrame(1);

        SourceInitialized += (_, _) => PositionDock();
        Loaded += (_, _) =>
        {
            PositionDock();
            Present();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RefreshGeometry);
        MouseMove += (_, e) =>
        {
            if (SystemParameters.ClientAreaAnimation)
                SetPointer(e.GetPosition(Surface).X);
        };
        MouseLeave += (_, _) => SetPointer(double.NaN);
        PreviewKeyDown += OnDockKeyDown;
        _feedbackTimeout.Tick += (_, _) =>
        {
            _feedbackTimeout.Stop();
            Feedback.Visibility = Visibility.Collapsed;
        };
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
    }

    internal nint MonitorHandle => _monitor.Handle;
    internal void OpenOptions() => _session.ShowOptions();
    internal (Point Anchor, Rect WorkArea) LauncherPlacement() =>
        (Surface.PointToScreen(new Point(Width / 2, 54)), _monitor.WorkArea);

    internal ImageSource? LauncherIcon(string appId) =>
        (_buttons.FirstOrDefault(button => StringComparer.OrdinalIgnoreCase.Equals(button.App?.Id ?? button.RunningKey, appId))?.Icon.Child as Image)?.Source;

    internal void UpdateAppearance()
    {
        Height = _session.Preferences.IconSize + 75;
        HitArea.Height = _session.Preferences.IconSize + 14;
        foreach (var button in _buttons)
            UpdateButtonSize(button);
        DrawFrame(1);
        RefreshGeometry();
    }

    private void UpdateButtonSize(DockButton button)
    {
        var size = _session.Preferences.IconSize;
        button.Button.Width = ButtonWidth;
        button.Button.Height = size + 14;
        button.Icon.Width = button.Icon.Height = size + 6;
        if (button.Icon.Child is Image image)
            image.Width = image.Height = size;
        else if (button.Icon.Child is TextBlock glyph)
            glyph.FontSize = size * .67;
    }

    internal void Present()
    {
        if (SystemParameters.ClientAreaAnimation)
        {
            PresentationOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(245))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
        }
    }

    internal void UpdateMonitor(DisplayMonitor monitor)
    {
        if (_monitor == monitor)
            return;
        _monitor = monitor;
        RefreshGeometry();
    }

    private int ReservationPixels => (int)Math.Ceiling(ReservedHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);

    private void RefreshGeometry()
    {
        PositionDock();
        if (_reservation is { } reservation &&
            (reservation.MonitorBounds != _monitor.Bounds || reservation.HeightPixels != ReservationPixels))
        {
            reservation.MonitorBounds = _monitor.Bounds;
            reservation.HeightPixels = ReservationPixels;
            reservation.Reposition();
        }
    }

    internal void PositionAboveTray(IReadOnlyList<Rect> trays)
    {
        var top = double.PositiveInfinity;
        foreach (var tray in trays)
        {
            var visible = Rect.Intersect(_monitor.Bounds, tray);
            if (!visible.IsEmpty && visible.Height > 4 &&
                visible.Bottom >= _monitor.Bounds.Bottom - 4 && visible.Width > _monitor.Bounds.Width / 2)
                top = Math.Min(top, visible.Top);
        }
        if (_trayTop == top)
            return;
        _trayTop = top;
        PositionDock();
    }

    private void PositionDock()
    {
        var window = new WindowInteropHelper(this).Handle;
        if (window == 0)
            return;

        var workArea = _monitor.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bottom = _reservation is { Bounds.IsEmpty: false } reservation
            ? reservation.Bounds.Bottom : workArea.Bottom;
        bottom = Math.Min(bottom, _trayTop);
        Width = PlateWidth + 48;
        var left = workArea.Left + (workArea.Width - Width * dpi.DpiScaleX) / 2;
        var top = bottom - (Height + 3) * dpi.DpiScaleY;
        DisplayMonitor.MoveWindow(window, (int)Math.Round(left), (int)Math.Round(top));
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => OnSystemParametersChanged(sender, e));
            return;
        }

        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation) && !SystemParameters.ClientAreaAnimation)
            SetPointer(double.NaN);
    }

    private void AddButton(PinnedApp? app, DesktopWindow? running = null, DockControl control = DockControl.App)
    {
        var name = app?.Name ?? running?.MainProcess ?? (control switch
        {
            DockControl.Start => "Abrir painel do Íris",
            DockControl.Options => "Opções do Íris",
            _ => "Janelas",
        });
        var tileBrush = new SolidColorBrush(Colors.White) { Opacity = .075 };
        var icon = new Border
        {
            Width = 34, Height = 34,
            Background = tileBrush,
            CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 0, 0),
            RenderTransformOrigin = new Point(.5, 1),
        };

        var scale = new ScaleTransform();
        var lift = new TranslateTransform();
        icon.RenderTransform = new TransformGroup { Children = { scale, lift } };
        var image = new Image
        {
            Width = 27, Height = 27,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        icon.Child = image;
        if (control == DockControl.Start)
            icon.Child = new ContentControl { Template = (ControlTemplate)FindResource("WindowsStartMark"), Focusable = false, IsHitTestVisible = false };
        else if (control != DockControl.App)
        {
            icon.Child = new TextBlock
            {
                Text = control switch
                {
                    DockControl.Options => "\uE713",
                    _ => "\uE7C4",
                },
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 17, Foreground = Brush("#FFF1FBF6"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var indicator = new Border
        {
            Width = 3, Height = 3,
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
            Width = ButtonWidth, Height = 42,
            Style = (Style)FindResource("DockButton"),
            Content = content,
            RenderTransform = shift,
            ToolTip = name,
        };
        AutomationProperties.SetName(button, name);
        var id = app?.Id ?? (running is null ? control.ToString() : $"Running.{++_nextRunningId}");
        AutomationProperties.SetAutomationId(button, "Dock." + id);
        AutomationProperties.SetAutomationId(image, "Icon." + id);
        ToolTipService.SetInitialShowDelay(button, 300);
        ToolTipService.SetPlacement(button, PlacementMode.Top);
        Canvas.SetTop(button, 54);
        var visual = new DockButton(app, running?.AppKey, control, icon, button, indicator, tileBrush, shift, scale, lift);
        UpdateButtonSize(visual);
        button.Click += async (_, _) => await OnButtonClick(visual);
        button.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            OpenMenu(visual, MatchingWindows(visual, _session.Capture()), includeCommands: true);
        };
        button.ContextMenu = new ContextMenu();
        Surface.Children.Add(button);
        if (running is null)
            _buttons.Add(visual);
        else
            _buttons.Insert(_buttons.FindIndex(button => button.IsSwitcher), visual);
        if (control == DockControl.App)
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
        if (visual.Control == DockControl.Start)
        {
            _session.ToggleLauncher(this);
            return;
        }
        if (visual.Control == DockControl.Options)
        {
            _session.ShowOptions();
            return;
        }
        var snapshot = _session.Capture();
        RefreshIndicators(snapshot);
        var windows = MatchingWindows(visual, snapshot);

        if (visual.IsSwitcher || windows.Count > 1)
        {
            OpenMenu(visual, windows, includeCommands: false);
            return;
        }
        if (windows.Count == 1)
        {
            await SelectWindow(windows[0], toggle: true);
            return;
        }

        if (visual.App is { } app)
            Launch(app);
    }

    private IReadOnlyList<DesktopWindow> MatchingWindows(DockButton visual, DesktopSnapshot snapshot) =>
        snapshot.Windows.Where(window => visual.IsSwitcher || visual.Matches(window))
            .OrderByDescending(window => DisplayMonitor.HandleForWindow(window.Handle) == _monitor.Handle)
            .ToArray();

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

    private Task SelectWindow(DesktopWindow window, bool toggle = false)
    {
        var monitorDock = _session.ForWindow(window.Handle) ?? this;
        return monitorDock.ActivateWindow(window, monitorDock.FindButton(window) ?? monitorDock.SwitcherButton, toggle);
    }

    internal Task OpenLauncherWindow(DesktopWindow window) => SelectWindow(window);

    internal Task OpenLauncherPin(PinnedApp app)
    {
        if (_session.Capture().Windows.FirstOrDefault(app.Matches) is { } window)
            return SelectWindow(window);
        Launch(app);
        return Task.CompletedTask;
    }

    internal Task OpenInstalledApp(InstalledApp app)
    {
        try { InstalledApps.Open(app); }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
            System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            Notify($"Não foi possível abrir {app.Name}.");
        }
        return Task.CompletedTask;
    }

    private async Task ActivateWindow(DesktopWindow window, DockButton target, bool toggle)
    {
        // A native popup can return focus to its owner when it closes.
        await Dispatcher.Yield(DispatcherPriority.Input);
        if (!DesktopWindows.Exists(window.Handle))
        {
            Notify("Essa janela foi fechada.");
            return;
        }

        _windowMotion.Cancel();
        if (toggle && _session.ActiveWindow == window.Handle && !DesktopWindows.IsMinimized(window.Handle))
        {
            MinimizeWindow(window, target);
            return;
        }

        if (_session.Preferences.AnimateWindows && DesktopWindows.IsMinimized(window.Handle) &&
            _windowMotion.TryPlay(window.Handle, BoundsFor(window.Handle), IconBounds(target), minimize: false) is { } animation &&
            !await animation)
            return;

        if (DesktopWindows.IsMinimized(window.Handle))
            MarkOwnTransition(window.Handle, minimize: false);
        DesktopWindows.Activate(window.Handle);
        await Task.Delay(140);
        if (DesktopWindows.IsForeground(window.Handle))
            RefreshIndicators(_session.Capture());
        else if (DesktopWindows.Exists(window.Handle))
            Notify("O Windows não trouxe essa janela para frente.");
    }

    private void MinimizeWindow(DesktopWindow window, DockButton? target)
    {
        var bounds = DesktopWindows.VisualBounds(window.Handle);
        if (!bounds.IsEmpty)
            _lastBounds[window.Handle] = bounds;
        MarkOwnTransition(window.Handle, minimize: true);
        if (_session.Preferences.AnimateWindows && target is not null)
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

    internal void OnSystemTransition(nint handle, bool minimize)
    {
        if (_ownTransitions.TryGetValue(handle, out var own) && own.Minimize == minimize)
        {
            _ownTransitions.Remove(handle);
            if (Stopwatch.GetTimestamp() <= own.Until)
                return;
        }
        if (!_session.Preferences.AnimateWindows)
            return;
        var window = _snapshot.Windows.FirstOrDefault(window => window.Handle == handle);
        if (window is null || FindButton(window) is not { } button)
            return;

        var live = DesktopWindows.VisualBounds(handle);
        var bounds = live.IsEmpty ? BoundsFor(handle) : live;
        _windowMotion.TryPlay(handle, bounds, IconBounds(button), minimize);
    }

    private DockButton? FindButton(DesktopWindow window) => _buttons.FirstOrDefault(button => button.Matches(window));
    private DockButton SwitcherButton => _buttons.First(button => button.IsSwitcher);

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
            AutomationProperties.SetAutomationId(item, $"Window.{window.Handle.ToInt64():X}");
            item.Click += async (_, _) => await SelectWindow(window);
            menu.Items.Add(item);
        }

        if (includeCommands && windows.FirstOrDefault(window => !DesktopWindows.IsMinimized(window.Handle)) is { } visible)
        {
            menu.Items.Add(new Separator());
            var minimize = new MenuItem { Header = "Minimizar janela" };
            minimize.Click += (_, _) =>
            {
                var monitorDock = _session.ForWindow(visible.Handle) ?? this;
                monitorDock.MinimizeWindow(visible, monitorDock.FindButton(visible) ?? monitorDock.SwitcherButton);
            };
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
            var options = new MenuItem { Header = "Opções do Íris" };
            options.Click += (_, _) => _session.ShowOptions();
            menu.Items.Add(options);
            var reserve = new MenuItem
            {
                Header = "Reservar espaço para o dock",
                IsCheckable = true, IsChecked = _reservation is not null,
            };
            reserve.Click += (_, _) => ToggleReservation();
            menu.Items.Add(reserve);
            var replace = new MenuItem
            {
                Header = _session.IsReplacingTaskbar ? "Restaurar as barras do Windows" : "Assumir as barras do Windows",
            };
            replace.Click += async (_, _) => await _session.ToggleReplacement();
            menu.Items.Add(replace);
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
            exit.Click += (_, _) => _session.Exit();
            menu.Items.Add(exit);
        }

        menu.Closed += (_, _) =>
        {
            if (_menu == menu)
                _menu = null;
        };
        menu.IsOpen = true;
    }

    internal void RefreshIndicators(DesktopSnapshot snapshot)
    {
        _snapshot = snapshot;
        var handles = snapshot.Windows.Select(window => window.Handle).ToHashSet();
        foreach (var handle in _lastBounds.Keys.Where(handle => !handles.Contains(handle)).ToArray())
            _lastBounds.Remove(handle);
        var now = Stopwatch.GetTimestamp();
        foreach (var handle in _ownTransitions.Keys.Where(handle => _ownTransitions[handle].Until < now).ToArray())
            _ownTransitions.Remove(handle);
        foreach (var window in snapshot.Windows)
        {
            var bounds = DisplayMonitor.HandleForWindow(window.Handle) == _monitor.Handle
                ? DesktopWindows.VisualBounds(window.Handle) : Rect.Empty;
            if (!bounds.IsEmpty)
                _lastBounds[window.Handle] = bounds;
        }

        if (_menu is not { IsOpen: true })
            SyncRunningApps(snapshot);
        foreach (var button in _buttons)
        {
            if (button.Control != DockControl.App)
                continue;

            var windows = MatchingWindows(button, snapshot);
            var active = windows.Any(window => window.Handle == _session.ActiveWindow &&
                DisplayMonitor.HandleForWindow(window.Handle) == _monitor.Handle);
            button.Indicator.Width = active ? 12 : 3;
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
            .Where(window => DisplayMonitor.HandleForWindow(window.Handle) == _monitor.Handle &&
                !_buttons.Any(button => button.App?.Matches(window) == true))
            .DistinctBy(window => window.AppKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(window => window.AppKey, StringComparer.OrdinalIgnoreCase);
        var logicalWidth = _monitor.WorkArea.Width / VisualTreeHelper.GetDpi(this).DpiScaleX;
        var capacity = Math.Max(7, (int)((logicalWidth - 90) / Pitch));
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
        if (_reservation is not null)
        {
            RemoveReservation();
            return;
        }
        ReserveSpace();
    }

    private bool ReserveSpace()
    {
        var reservation = new WorkAreaReservation
        {
            MonitorBounds = _monitor.Bounds,
            HeightPixels = ReservationPixels,
        };
        _reservation = reservation;
        reservation.Changed += PositionDock;
        reservation.FullScreenChanged += fullScreen => Topmost = !fullScreen;
        if (!reservation.Start())
        {
            reservation.Dispose();
            _reservation = null;
            Notify("Não foi possível reservar espaço para o dock.");
            return false;
        }
        PositionDock();
        return true;
    }

    private void RemoveReservation()
    {
        _reservation?.Dispose();
        _reservation = null;
        _replacementReservedSpace = false;
        Topmost = true;
        PositionDock();
    }

    internal void ReserveForReplacement()
    {
        _replacementReservedSpace = _reservation is null && ReserveSpace();
        PositionDock();
    }

    internal void ReleaseReplacementReservation()
    {
        if (_replacementReservedSpace)
            RemoveReservation();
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

    internal void Notify(string message)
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
        (Width - PlateWidth) / 2 + PlatePadding + index * Pitch + GapsBefore(index);

    private double GapsBefore(int index)
    {
        var gaps = 0.0;
        for (var i = 1; i < index; i++)
        {
            if (HasDividerBefore(i))
                gaps += GroupGap;
        }
        if (index < _buttons.Count && HasDividerBefore(index))
            gaps += GroupGap;
        return gaps;
    }

    private bool HasDividerBefore(int index) =>
        index > 0 && (_buttons[index - 1].Control == DockControl.Start || _buttons[index].IsSwitcher ||
            (_buttons[index - 1].App is not null && _buttons[index].RunningKey is not null));

    private bool DrawFrame(double fraction)
    {
        var magnification = _session.Preferences.Magnification / 100.0;
        var tracking = !double.IsNaN(_pointerX) && SystemParameters.ClientAreaAnimation && magnification > 0;
        var moving = false;
        var extraWidth = 0.0;
        for (var index = 0; index < _buttons.Count; index++)
        {
            var button = _buttons[index];
            var center = BaseLeft(index) + ButtonWidth / 2;
            var distance = (_pointerX - center) / 49;
            var target = tracking ? Math.Exp(-distance * distance) : 0;
            var next = button.Weight + (target - button.Weight) * fraction;
            if (Math.Abs(target - next) < .002)
                next = target;
            moving |= next != target;
            button.Weight = next;
            extraWidth += next * ExpansionAtCenter;
        }

        HitArea.Width = PlateWidth + extraWidth;
        Canvas.SetLeft(HitArea, (Width - HitArea.Width) / 2);
        var shift = -extraWidth / 2;
        for (var index = 0; index < _buttons.Count; index++)
        {
            var button = _buttons[index];
            var extra = button.Weight * ExpansionAtCenter;
            var baseLeft = BaseLeft(index);
            Canvas.SetLeft(button.Button, baseLeft);
            button.Shift.X = shift + extra / 2;
            button.Scale.ScaleX = button.Scale.ScaleY = 1 + magnification * button.Weight;
            button.Lift.Y = -2.5 * button.Weight;
            button.TileBrush.Opacity = .055 * button.Weight;
            shift += extra;
        }
        return moving;
    }

    private void StopRendering()
    {
        CompositionTarget.Rendering -= OnRender;
        _rendering = false;
    }

    internal void CloseForSession()
    {
        _sessionClosing = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_sessionClosing)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, _session.Exit);
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _feedbackTimeout.Stop();
        _windowMotion.Dispose();
        _reservation?.Dispose();
        StopRendering();
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        base.OnClosed(e);
    }

    private static Color ColorOf(string rgb) => (Color)ColorConverter.ConvertFromString(rgb);
    private static Brush Brush(string rgb) => new SolidColorBrush(ColorOf(rgb));

    private enum DockControl { App, Start, Windows, Options }

    private sealed record DockButton(PinnedApp? App, string? RunningKey, DockControl Control,
        Border Icon, Button Button, Border Indicator, SolidColorBrush TileBrush, TranslateTransform Shift,
        ScaleTransform Scale, TranslateTransform Lift)
    {
        public double Weight { get; set; }
        public bool IsSwitcher => Control == DockControl.Windows;
        public bool Matches(DesktopWindow window) =>
            App?.Matches(window) ?? (RunningKey is not null && StringComparer.OrdinalIgnoreCase.Equals(RunningKey, window.AppKey));
    }
}

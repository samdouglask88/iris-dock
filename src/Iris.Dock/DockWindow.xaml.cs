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
    private double ExpansionAtCenter => (_session.Preferences.IconSize + 6) * _session.Preferences.Magnification / 100.0;
    private double DropGap => ButtonWidth * .9 + 8;
    private double HoverReserve => Math.Max(Math.Ceiling(ExpansionAtCenter * 4 + 24), DropGap + 8);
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
    private double _hoverAnchorX;
    private TimeSpan? _lastFrame;
    private bool _rendering;
    private ContextMenu? _menu;
    private WorkAreaReservation? _reservation;
    private bool _replacementReservedSpace;
    private bool _sessionClosing;
    private double _trayTop = double.PositiveInfinity;
    private DesktopSnapshot _snapshot = new(0, []);
    private int _nextRunningId;
    private readonly Border _dropMarker;
    private readonly ScaleTransform _dropMarkerScale = new(1, 1);
    private readonly TranslateTransform _dropMarkerOffset = new();
    private int? _dropGapIndex;
    private DockButton? _dragSource;
    private DockWindow? _reorderDock;
    private Point _dragOrigin;
    private bool _dragging;
    private bool _externalDragOver;
    private int _externalDragVersion;
    private Task<ImageSource?>? _externalIcon;
    private bool _positionPending;

    internal DockWindow(DockSession session, DisplayMonitor monitor)
    {
        _session = session;
        _monitor = monitor;
        InitializeComponent();

        _dropMarker = new Border
        {
            Width = 3, Height = 27,
            Background = Brush("#FF9EEBFF"),
            CornerRadius = new CornerRadius(2),
            RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = new TransformGroup { Children = { _dropMarkerScale, _dropMarkerOffset } },
            IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        Canvas.SetTop(_dropMarker, 61);
        Panel.SetZIndex(_dropMarker, 2);
        Surface.Children.Add(_dropMarker);
        AddButton(null, control: DockControl.Start);
        AddButton(null, control: DockControl.Windows);
        AddButton(null, control: DockControl.Options);
        UpdateAppearance();
        DrawFrame(1);

        SourceInitialized += (_, _) =>
        {
            DesktopWindows.MarkAsToolWindow(new WindowInteropHelper(this).Handle);
            PositionDock();
        };
        Loaded += (_, _) =>
        {
            PositionDock();
            Present();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RefreshGeometry);
        MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed && !_dragging && !_externalDragOver && SystemParameters.ClientAreaAnimation)
                SetPointer(e.GetPosition(Surface).X);
        };
        MouseLeave += (_, _) => SetPointer(double.NaN);
        AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(OnDragMove), handledEventsToo: true);
        AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(OnDragEnd), handledEventsToo: true);
        LostMouseCapture += (_, _) =>
        {
            if (_dragSource is not null && Mouse.Captured != Surface)
                EndDrag();
        };
        PreviewKeyDown += OnDockKeyDown;
        _feedbackTimeout.Tick += (_, _) =>
        {
            _feedbackTimeout.Stop();
            Feedback.Visibility = Visibility.Collapsed;
        };
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
    }

    internal nint MonitorHandle => _monitor.Handle;
    internal DisplayMonitor Monitor => _monitor;
    internal void OpenOptions() => _session.ShowOptions();
    internal (Point Anchor, Rect WorkArea) LauncherPlacement() =>
        (Surface.PointToScreen(new Point(Width / 2, 54)), _monitor.WorkArea);

    internal ImageSource? LauncherIcon(string appId) =>
        (_buttons.FirstOrDefault(button => DockLayout.Keys.Equals(button.Id, appId))?.Icon.Child as Image)?.Source;

    internal ImageSource[] PreviewIcons() => _buttons
        .Where(button => button.Control == DockControl.App)
        .Select(button => (button.Icon.Child as Image)?.Source)
        .OfType<ImageSource>().Take(5).ToArray();

    internal IEnumerable<string> VisibleAppIds =>
        _buttons.Where(button => button.Control == DockControl.App).Select(button => button.Id);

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
        if (_trayTop == top && !_positionPending)
            return;
        _trayTop = top;
        PositionDock();
    }

    private void PositionDock()
    {
        if (_dragSource is not null && Mouse.LeftButton == MouseButtonState.Pressed)
        {
            _positionPending = true;
            return;
        }
        _positionPending = false;

        var window = new WindowInteropHelper(this).Handle;
        if (window == 0)
            return;

        var workArea = _monitor.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bottom = _reservation is { Bounds.IsEmpty: false } reservation
            ? reservation.Bounds.Bottom : workArea.Bottom;
        bottom = Math.Min(bottom, _trayTop);
        Width = Math.Min(PlateWidth + HoverReserve, workArea.Width / dpi.DpiScaleX);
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

    private DockButton AddButton(PinnedApp? app, DesktopWindow? running = null, DockControl control = DockControl.App)
    {
        var name = app?.Name ?? running?.MainProcess ?? (control switch
        {
            DockControl.Start => "Abrir painel do Íris",
            DockControl.Options => "Opções do Íris",
            _ => "Janelas",
        });
        var icon = new Border
        {
            Width = 34, Height = 34,
            CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 0, 0),
            RenderTransformOrigin = new Point(.5, 1),
        };

        var scale = new ScaleTransform();
        var lift = new TranslateTransform();
        var arrival = new TranslateTransform();
        var arrivalScale = new ScaleTransform();
        icon.RenderTransform = new TransformGroup { Children = { scale, lift, arrivalScale, arrival } };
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
        var gapShift = new TranslateTransform();
        var button = new Button
        {
            Width = ButtonWidth, Height = 42,
            Style = (Style)FindResource("DockButton"),
            Content = content,
            RenderTransform = new TransformGroup { Children = { shift, gapShift } },
            ToolTip = name,
        };
        AutomationProperties.SetName(button, name);
        var id = app?.Id ?? (running is null ? control.ToString() : $"Running.{++_nextRunningId}");
        AutomationProperties.SetAutomationId(button, "Dock." + id);
        AutomationProperties.SetAutomationId(image, "Icon." + id);
        ToolTipService.SetInitialShowDelay(button, 300);
        ToolTipService.SetPlacement(button, PlacementMode.Top);
        Canvas.SetTop(button, 54);
        var appId = app?.Id ?? (running is not null ? _session.IdForWindow(running) : id);
        bool Matches(DesktopWindow window) => app?.Matches(window) ??
            (running is not null && DockLayout.Keys.Equals(appId, _session.IdForWindow(window)));
        var visual = new DockButton(appId, app, Matches, control, icon, button, indicator, shift, scale, lift, arrival, arrivalScale, gapShift);
        UpdateButtonSize(visual);
        button.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left)
                return;
            StopRendering();
            ToolTipService.SetIsEnabled(button, false);
            if (!Mouse.Capture(Surface))
                return;
            _dragSource = visual;
            _dragOrigin = e.GetPosition(Surface);
            button.Focus();
            icon.Opacity = .86;
            e.Handled = true;
        }), handledEventsToo: true);
        button.MouseLeave += (_, _) => ToolTipService.SetIsEnabled(button, true);
        button.Click += async (_, _) => await OnButtonClick(visual);
        button.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (_dragSource is not null)
                return;
            e.Handled = true;
            OpenButtonMenu();
        };
        button.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            if (_dragSource is null)
                OpenButtonMenu();
        };
        button.ContextMenu = new ContextMenu();
        void OpenButtonMenu() => OpenMenu(visual, MatchingWindows(visual, _session.Capture()), includeCommands: true);
        Surface.Children.Add(button);
        if (control == DockControl.App)
        {
            _buttons.Insert(_buttons.FindIndex(button => button.IsSwitcher), visual);
            visual.IconReady = SetShellIcon(image, app, running);
        }
        else
            _buttons.Add(visual);
        return visual;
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
            await LaunchAsync(app);
    }

    private IReadOnlyList<DesktopWindow> MatchingWindows(DockButton visual, DesktopSnapshot snapshot) =>
        snapshot.Windows.Where(window => visual.IsSwitcher || visual.Matches(window))
            .OrderByDescending(window => DisplayMonitor.HandleForWindow(window.Handle) == _monitor.Handle)
            .ToArray();

    private async Task LaunchAsync(PinnedApp app, bool launchAnother = false)
    {
        if (!launchAnother && _launching.TryGetValue(app.Id, out var until) && Stopwatch.GetTimestamp() < until)
            return;

        _launching[app.Id] = long.MaxValue;
        if (SystemParameters.ClientAreaAnimation && _buttons.FirstOrDefault(button => button.App == app) is { } target)
            target.Icon.BeginAnimation(OpacityProperty, new DoubleAnimation(.8, 1, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
        try
        {
            await InstalledApps.RunInStaAsync(app.Launch);
            if (_sessionClosing)
                return;
            _session.RecordUse(app);
            _launching[app.Id] = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
            System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            _launching.Remove(app.Id);
            if (!_sessionClosing)
                Notify($"Não foi possível abrir {app.Name}.");
        }
    }

    private Task SelectWindow(DesktopWindow window, bool toggle = false)
    {
        var monitorDock = _session.ForWindow(window.Handle) ?? this;
        return monitorDock.ActivateWindow(window, monitorDock.FindButton(window) ?? monitorDock.SwitcherButton, toggle);
    }

    internal Task OpenLauncherWindow(DesktopWindow window) => SelectWindow(window);
    internal DockPin PinForInstalled(InstalledApp app) => _session.PinForInstalled(app);
    internal bool DragLauncherApp(UIElement source, DockPin pin, ImageSource? icon, Task<ImageSource?>? iconTask) =>
        _session.DragApp(source, pin, icon, iconTask);

    internal Task OpenLauncherPin(PinnedApp app)
    {
        if (_session.Capture().Windows.FirstOrDefault(app.Matches) is { } window)
            return SelectWindow(window);
        return LaunchAsync(app);
    }

    internal async Task OpenInstalledApp(InstalledApp app)
    {
        try
        {
            await InstalledApps.RunInStaAsync(() => InstalledApps.Open(app));
            if (!_sessionClosing)
                _session.RecordUse(app);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
            System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            if (!_sessionClosing)
                Notify($"Não foi possível abrir {app.Name}.");
        }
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

        if (_windowMotion.IsRestoring(window.Handle))
            return;
        _windowMotion.Cancel();
        if (toggle && _session.ActiveWindow == window.Handle && !DesktopWindows.IsMinimized(window.Handle))
        {
            MinimizeWindow(window, target);
            return;
        }

        void ActivateTarget()
        {
            if (DesktopWindows.IsMinimized(window.Handle))
                MarkOwnTransition(window.Handle, minimize: false);
            DesktopWindows.Activate(window.Handle);
        }

        if (_session.Preferences.AnimateWindows && DesktopWindows.IsMinimized(window.Handle) &&
            _windowMotion.TryPlay(window.Handle, BoundsFor(window.Handle), IconBounds(target), minimize: false,
                handoff: ActivateTarget) is { } animation)
        {
            if (!await animation)
                return;
        }
        else
            ActivateTarget();
        await Task.Delay(140);
        if (DesktopWindows.IsForeground(window.Handle))
        {
            _session.RecordUse(window);
            RefreshIndicators(_session.Capture());
        }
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

    internal void ShowWindowsAt(FrameworkElement anchor) =>
        OpenMenu(SwitcherButton, MatchingWindows(SwitcherButton, _session.Capture()), includeCommands: false, anchor);

    internal void CloseMenuAt(FrameworkElement anchor)
    {
        if (_menu?.PlacementTarget == anchor)
            _menu.IsOpen = false;
    }

    private void OpenMenu(DockButton visual, IReadOnlyList<DesktopWindow> windows, bool includeCommands, FrameworkElement? anchor = null)
    {
        if (_menu is not null)
            _menu.IsOpen = false;

        var styledSwitcher = !SystemParameters.HighContrast;
        var menu = new ContextMenu
        {
            PlacementTarget = anchor ?? visual.Button,
            Placement = anchor is null ? PlacementMode.Top : PlacementMode.Bottom,
            VerticalOffset = anchor is null ? -6 : 6,
            MaxHeight = Math.Max(100, _monitor.WorkArea.Height / VisualTreeHelper.GetDpi(this).DpiScaleY - Height),
            MaxWidth = styledSwitcher ? 392 : 430,
        };
        if (styledSwitcher)
            menu.Style = (Style)FindResource("WindowSwitcherMenu");
        _menu = menu;
        foreach (var window in (includeCommands ? Array.Empty<DesktopWindow>() : windows))
        {
            var label = !styledSwitcher && window.Title.Length > 84 ? window.Title[..81] + "…" : window.Title;
            var item = new MenuItem { Header = label, ToolTip = window.Title };
            if (styledSwitcher)
            {
                var icon = (_session.ForWindow(window.Handle) ?? this).LauncherIcon(_session.IdForWindow(window));
                item.Icon = icon is null ? MenuGlyph("\uE7C4") : new Image { Source = icon, Width = 16, Height = 16 };
                if (window.Handle == _session.ActiveWindow)
                {
                    item.FontWeight = FontWeights.SemiBold;
                    item.Foreground = Brush("#FFD0F2FF");
                }
            }
            AutomationProperties.SetAutomationId(item, $"Window.{window.Handle.ToInt64():X}");
            item.Click += async (_, _) => await SelectWindow(window);
            menu.Items.Add(item);
        }

        if (includeCommands)
        {
            foreach (var targetWindow in windows)
            {
                var commands = new MenuItem { Header = targetWindow.Title, ToolTip = targetWindow.Title,
                    Icon = new Image { Source = LauncherIcon(visual.Id), Width=16, Height=16 } };
                var restore = new MenuItem { Header = "Mostrar janela" };
                restore.Click += async (_, _) => await SelectWindow(targetWindow);
                commands.Items.Add(restore);
                var minimize = new MenuItem { Header = "Minimizar" };
                minimize.Click += (_, _) => DesktopWindows.MinimizeWindow(targetWindow.Handle);
                commands.Items.Add(minimize);
                var maximize = new MenuItem { Header = "Maximizar" };
                maximize.Click += (_, _) => DesktopWindows.Maximize(targetWindow.Handle);
                commands.Items.Add(maximize);
                foreach (var monitor in DisplayMonitor.All().Where(m => m.Handle != DisplayMonitor.HandleForWindow(targetWindow.Handle)))
                {
                    var move = new MenuItem { Header = "Mover para " + monitor.Label };
                    move.Click += (_, _) => DesktopWindows.MoveToMonitor(targetWindow.Handle, monitor);
                    commands.Items.Add(move);
                }
                var closeWindow = new MenuItem { Header = "Fechar janela" };
                closeWindow.Click += (_, _) => DesktopWindows.CloseNormally(targetWindow.Handle);
                commands.Items.Add(closeWindow);
                menu.Items.Add(commands);
            }
        }
        if (includeCommands)
        {
            var executable = windows.Select(w=>w.Executable).FirstOrDefault(path=>path is not null && BrowserActions.Arguments(path,false) is not null)
                ?? (visual.App is { } pinnedBrowser && BrowserActions.Arguments(pinnedBrowser.AvailableTarget,false) is not null ? pinnedBrowser.AvailableTarget : null);
            if(executable is not null)
            {
                foreach(var privateWindow in new[]{false,true})
                {
                    var browserItem = new MenuItem {Header=privateWindow ? "Nova janela privativa" : "Nova janela", Icon=MenuGlyph(privateWindow ? "\uE72E" : "\uE78B")};
                    browserItem.Click += async (_,_)=>
                    {
                        try { await InstalledApps.RunInStaAsync(()=>BrowserActions.Open(executable,privateWindow)); }
                        catch(Exception ex) when(ex is Win32Exception or InvalidOperationException) {Notify("Não foi possível abrir a janela do navegador.");}
                    };
                    menu.Items.Add(browserItem);
                }
            }
        }
        if (includeCommands && visual.App is { } app)
        {
            if (windows.Count > 0)
                menu.Items.Add(new Separator());
            var open = new MenuItem { Header = $"Abrir {app.Name}" };
            open.Click += async (_, _) => await LaunchAsync(app, launchAnother: true);
            menu.Items.Add(open);
            if (System.IO.File.Exists(app.LaunchTarget))
            {
                var location = new MenuItem { Header = "Abrir localização" };
                location.Click += (_, _) => DesktopCommands.Open(System.IO.Path.GetDirectoryName(app.LaunchTarget)!);
                menu.Items.Add(location);
                var properties = new MenuItem { Header = "Propriedades" };
                properties.Click += (_, _) => DesktopCommands.Properties(app.LaunchTarget);
                menu.Items.Add(properties);
            }
        }

        if (includeCommands && visual.Control == DockControl.App)
        {
            var audio = new MenuItem { Header = "Controlar áudio dos aplicativos" };
            audio.Click += (_, _) => _session.OpenAudio(this);
            menu.Items.Add(audio);
        }
        if (includeCommands && visual.Control == DockControl.App)
        {
            var pinned = visual.App is not null;
            var pin = pinned ? new DockPin(visual.Id) :
                windows.FirstOrDefault() is { } running ? _session.PinForWindow(running) : null;
            if (pin is not null)
            {
                menu.Items.Add(new Separator());
                var toggle = new MenuItem { Header = pinned ? "Desafixar do dock" : "Fixar no dock" };
                toggle.Click += (_, _) => _session.SetPinned(pin, !pinned);
                menu.Items.Add(toggle);
            }
        }

        if (visual.IsSwitcher)
        {
            var shown = VisibleAppIds.ToHashSet(DockLayout.Keys);
            var overflow = _session.PinnedApps.Where(app => !shown.Contains(app.Id)).ToArray();
            if (overflow.Length > 0)
            {
                var extra = new MenuItem { Header = "Outros apps fixados", Icon = styledSwitcher ? MenuGlyph("\uE840") : null };
                foreach (var pinnedApp in overflow)
                {
                    var appItem = new MenuItem { Header = pinnedApp.Name };
                    var open = new MenuItem { Header = "Abrir" };
                    open.Click += async (_, _) =>
                    {
                        if (_session.Capture().Windows.FirstOrDefault(pinnedApp.Matches) is { } window)
                            await SelectWindow(window);
                        else
                            await LaunchAsync(pinnedApp);
                    };
                    var unpin = new MenuItem { Header = "Desafixar do dock" };
                    unpin.Click += (_, _) => _session.SetPinned(new DockPin(pinnedApp.Id), false);
                    appItem.Items.Add(open);
                    appItem.Items.Add(unpin);
                    extra.Items.Add(appItem);
                }
                menu.Items.Add(extra);
            }
        }

        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Nenhuma janela aberta", IsEnabled = false });

        if (visual.IsSwitcher)
        {
            var separator = new Separator();
            if (styledSwitcher)
                separator.Style = (Style)FindResource("WindowMenuSeparator");
            menu.Items.Add(separator);
            var manager = new MenuItem { Header = "Gerenciador de Tarefas", Icon = styledSwitcher ? MenuGlyph("\uE9D9") : null };
            manager.Click += (_, _) => DesktopCommands.TaskManager();
            menu.Items.Add(manager);
            var options = new MenuItem { Header = "Opções do Íris", Icon = styledSwitcher ? MenuGlyph("\uE713") : null };
            options.Click += (_, _) => _session.ShowOptions();
            menu.Items.Add(options);
            var reserve = new MenuItem
            {
                Header = "Reservar espaço para o dock",
                IsCheckable = true, IsChecked = _reservation is not null,
                Icon = styledSwitcher ? MenuGlyph("\uE73B") : null,
            };
            reserve.Click += (_, _) => ToggleReservation();
            menu.Items.Add(reserve);
            var replace = new MenuItem
            {
                Header = _session.IsReplacingTaskbar ? "Restaurar as barras do Windows" : "Assumir as barras do Windows",
                Icon = styledSwitcher ? MenuGlyph("\uE770") : null,
            };
            replace.Click += async (_, _) => await _session.ToggleReplacement();
            menu.Items.Add(replace);
            var taskbar = new MenuItem
            {
                Header = "Configurações da barra do Windows", Icon = styledSwitcher ? MenuGlyph("\uE7F4") : null,
            };
            taskbar.Click += (_, _) =>
            {
                try
                {
                    using var settings = Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
                }
                catch (Win32Exception) { Notify("Não foi possível abrir as configurações."); }
            };
            menu.Items.Add(taskbar);
            var exit = new MenuItem { Header = "Fechar Íris Dock", Icon = styledSwitcher ? MenuGlyph("\uE8BB") : null };
            exit.Click += (_, _) => _session.Exit();
            menu.Items.Add(exit);
        }

        menu.Closed += (_, _) =>
        {
            if (_menu == menu)
            {
                _menu = null;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (!_sessionClosing && _menu is null && !_dragging)
                        RefreshIndicators(_snapshot);
                });
            }
        };
        menu.IsOpen = true;
    }

    private static TextBlock MenuGlyph(string glyph) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14,
        Foreground = Brush("#FFAAC8D9"),
    };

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

        if (_menu is not { IsOpen: true } && _dragSource is null && !_externalDragOver)
            SyncApps(snapshot);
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

    private void SyncApps(DesktopSnapshot snapshot)
    {
        var applications = _session.PinnedApps.Select(app => new AppSlot(app.Id, app, null)).Concat(snapshot.Windows
            .Where(window => DisplayMonitor.HandleForWindow(window.Handle) == _monitor.Handle &&
                !_session.PinnedApps.Any(app => app.Matches(window)))
            .Select(window => new AppSlot(_session.IdForWindow(window), null, window)))
            .DistinctBy(slot => slot.Id, DockLayout.Keys);

        var ranks = _session.AppOrder.Select((id, index) => (id, index))
            .ToDictionary(pair => pair.id, pair => pair.index, DockLayout.Keys);
        int Rank(AppSlot slot) => ranks.GetValueOrDefault(slot.Id, int.MaxValue);
        var logicalWidth = _monitor.WorkArea.Width / VisualTreeHelper.GetDpi(this).DpiScaleX;
        var capacity = Math.Max(1, (int)((logicalWidth - HoverReserve - 2 * PlatePadding - 3 * GroupGap) / Pitch) - 3);
        var desired = applications.OrderByDescending(slot => slot.Pin is not null).ThenBy(Rank)
            .Take(capacity).OrderBy(Rank).ToArray();
        var existing = _buttons.Where(button => button.Control == DockControl.App).ToArray();
        if (existing.Length == desired.Length && existing.Zip(desired)
            .All(pair => DockLayout.Keys.Equals(pair.First.Id, pair.Second.Id) &&
                (pair.First.App is null) == (pair.Second.Pin is null)))
            return;

        var chosen = desired.ToDictionary(slot => slot.Id, DockLayout.Keys);
        var reusable = new Dictionary<string, DockButton>(DockLayout.Keys);
        foreach (var button in existing)
        {
            if (chosen.TryGetValue(button.Id, out var slot) && (button.App is null) == (slot.Pin is null))
                reusable.Add(button.Id, button);
            else
            {
                Surface.Children.Remove(button.Button);
                _buttons.Remove(button);
            }
        }

        var ordered = desired.Select(slot => reusable.TryGetValue(slot.Id, out var button)
            ? button : AddButton(slot.Pin, slot.Window)).ToArray();
        _buttons.RemoveAll(button => button.Control == DockControl.App);
        _buttons.InsertRange(1, ordered);
        for (var index = 0; index < _buttons.Count; index++)
            KeyboardNavigation.SetTabIndex(_buttons[index].Button, index);
        PositionDock();
        DrawFrame(1);
    }

    internal bool IsLauncherPinned(DockPin pin) => _session.PinnedApps.Any(a => DockLayout.Keys.Equals(a.Id, pin.Id));
    internal void SetLauncherPinned(DockPin pin, bool pinned) => _session.SetPinned(pin, pinned);

    internal void SetGameSuppressed(bool suppressed)
    {
        if (suppressed && IsVisible)
        {
            if (_menu is not null) _menu.IsOpen=false;
            Hide();
        }
        else if (!suppressed && !IsVisible) Show();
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

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (_dragSource is not { Control: DockControl.App } source || e.LeftButton != MouseButtonState.Pressed)
            return;
        var point = e.GetPosition(Surface);
        if (!_dragging)
        {
            if (WithinPressThreshold(point))
                return;
            _dragging = true;
            source.Icon.Opacity = .36;
            Cursor = Cursors.SizeWE;
            _pointerX = double.NaN;
            DrawFrame(1);
            StopRendering();
        }

        var screen = Surface.PointToScreen(point);
        _session.DragPreview.Move(this, screen, (source.Icon.Child as Image)?.Source, _session.Preferences.IconSize);
        var targetDock = _session.DockForDrop(screen);
        if (_reorderDock != targetDock)
        {
            _reorderDock?.ShowDropMarker(null);
            _reorderDock = targetDock;
        }
        if (targetDock is not null)
            targetDock.ShowDropMarker(targetDock.DropTarget(targetDock.Surface.PointFromScreen(screen), source));
        Cursor = IsUnpinDrop(source, point, targetDock) ? Cursors.Arrow : Cursors.SizeWE;
        e.Handled = true;
    }

    private static bool IsUnpinDrop(DockButton source, Point point, DockWindow? targetDock) =>
        source.App is not null && targetDock is null && point.Y <= 18;

    private bool WithinPressThreshold(Point point) =>
        Math.Abs(point.X - _dragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
        Math.Abs(point.Y - _dragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance;

    private async void OnDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _dragSource is not { } source)
            return;
        var point = e.GetPosition(Surface);
        var wasDragging = _dragging;
        var screen = Surface.PointToScreen(point);
        var preview = _session.DragPreview.PoseFor(this);
        var targetDock = wasDragging ? _session.DockForDrop(screen) : null;
        var target = targetDock?.DropTarget(targetDock.Surface.PointFromScreen(screen), source);
        var samePress = WithinPressThreshold(point) || (source.Button.IsLoaded &&
            source.Button.TransformToAncestor(Surface).TransformBounds(new Rect(source.Button.RenderSize)).Contains(point));
        EndDrag();
        e.Handled = true;
        if (target is { } drop)
        {
            _session.MoveApp(source.Id, drop.Button.Id, drop.After, targetDock!.VisibleAppIds);
            targetDock.AnimateDrop([source.Id], screen, preview);
        }
        else if (wasDragging && IsUnpinDrop(source, point, targetDock))
        {
            _session.SetPinned(new DockPin(source.Id), false);
        }
        if (_positionPending)
            PositionDock();
        if (IsMouseOver)
            SetPointer(Surface.PointFromScreen(screen).X);
        if (!wasDragging && samePress)
            await OnButtonClick(source);
    }

    internal bool ContainsDropPoint(Point screen)
    {
        if (!IsVisible || !IsLoaded)
            return false;
        var p = Surface.PointFromScreen(screen);
        var left = Canvas.GetLeft(HitArea);
        return p.Y >= 35 && p.Y <= Height && p.X >= left - 12 && p.X <= left + HitArea.Width + 12;
    }

    private (DockButton Button, bool After)? DropTarget(Point point, DockButton? source = null)
    {
        if (point.Y < 35 || point.Y > Height || point.X < 0 || point.X > Width)
            return null;
        DockButton? last = null;
        for (var index = 0; index < _buttons.Count; index++)
        {
            var button = _buttons[index];
            if (button.Control != DockControl.App || button == source)
                continue;
            if (point.X < BaseLeft(index) + ButtonWidth / 2)
                return (button, false);
            last = button;
        }
        return last is null ? null : (last, true);
    }

    private void ShowDropMarker((DockButton Button, bool After)? target)
    {
        if (target is { } slot)
        {
            var index = _buttons.IndexOf(slot.Button);
            var x = BaseLeft(index) + (slot.After ? ButtonWidth + 1 : -3);
            var previous = Canvas.GetLeft(_dropMarker);
            var entering = _dropMarker.Visibility != Visibility.Visible;
            Canvas.SetLeft(_dropMarker, x);
            _dropMarker.Visibility = Visibility.Visible;
            MoveDropGap(index + (slot.After ? 1 : 0));
            if (!SystemParameters.ClientAreaAnimation)
                return;
            if (entering)
            {
                _dropMarkerOffset.BeginAnimation(TranslateTransform.XProperty, null);
                _dropMarker.BeginAnimation(OpacityProperty, DropAnimation(.25, 1, 130));
                _dropMarkerScale.BeginAnimation(ScaleTransform.ScaleYProperty, DropAnimation(.38, 1, 180));
            }
            else if (Math.Abs(x - previous) > .5)
                _dropMarkerOffset.BeginAnimation(TranslateTransform.XProperty,
                    DropAnimation(previous + _dropMarkerOffset.X - x, 0, 125));
        }
        else
        {
            _dropMarker.Visibility = Visibility.Collapsed;
            MoveDropGap(null);
        }
    }

    private void MoveDropGap(int? index)
    {
        if (_dropGapIndex == index)
            return;
        _dropGapIndex = index;
        for (var i = 0; i < _buttons.Count; i++)
        {
            var shift = _buttons[i].GapShift;
            var from = shift.X;
            var to = index is { } slot && SystemParameters.ClientAreaAnimation
                ? (i < slot ? -1 : 1) * DropGap / 2 : 0;
            shift.X = to;
            if (SystemParameters.ClientAreaAnimation)
                shift.BeginAnimation(TranslateTransform.XProperty, DropAnimation(from, to, 180));
        }
    }

    private void OnExternalDragOver(object sender, DragEventArgs e)
    {
        var effect = PinDropEffect(e.AllowedEffects);
        var file = _session.DraggedApp is null ? DraggedFiles(e.Data).FirstOrDefault(DockPin.IsDroppable) : null;
        if (effect == DragDropEffects.None || (_session.DraggedApp is null && file is null))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        _externalDragVersion++;
        if (!_externalDragOver)
        {
            _externalDragOver = true;
            _pointerX = double.NaN;
            DrawFrame(1);
            StopRendering();
            if (file is not null && SystemParameters.ClientAreaAnimation)
                _ = LoadExternalIcon(file);
        }
        var at = e.GetPosition(Surface);
        if (_externalIcon is { IsCompletedSuccessfully: true } loaded)
            _session.DragPreview.Move(this, Surface.PointToScreen(at), loaded.Result, _session.Preferences.IconSize);
        ShowDropMarker(DropTarget(at) ?? (_buttons[0], true));
        e.Effects = effect;
        e.Handled = true;
    }

    private async Task LoadExternalIcon(string path)
    {
        var load = ShellIcons.LoadFileAsync(path);
        _externalIcon = load;
        try
        {
            var icon = await load;
            if (_externalIcon != load || !_externalDragOver || _sessionClosing)
                return;
            var mouse = System.Windows.Forms.Cursor.Position;
            _session.DragPreview.Move(this, new Point(mouse.X, mouse.Y), icon, _session.Preferences.IconSize);
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or ArgumentException) { }
    }

    private void OnExternalDragLeave(object sender, DragEventArgs e)
    {
        var version = ++_externalDragVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            // WPF raises leave and enter when crossing children of the same dock.
            if (version == _externalDragVersion)
                ClearExternalDrag();
        });
    }

    private void ClearExternalDrag()
    {
        _externalDragVersion++;
        _externalDragOver = false;
        _externalIcon = null;
        _session.DragPreview.Hide(this);
        ShowDropMarker(null);
    }

    private void OnExternalDrop(object sender, DragEventArgs e)
    {
        var position = e.GetPosition(Surface);
        var screen = Surface.PointToScreen(position);
        var preview = _session.DraggedApp is null ? _session.DragPreview.PoseFor(this) : _session.DragPreview.Pose;
        var target = DropTarget(position);
        ClearExternalDrag();
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var effect = PinDropEffect(e.AllowedEffects);
        if (effect == DragDropEffects.None)
            return;
        DockPin[] pins = _session.DraggedApp is { } pin
            ? [pin] : DraggedFiles(e.Data).Select(_session.PinForPath).OfType<DockPin>().ToArray();
        if (pins.Length == 0)
            return;
        _session.PinApps(pins, target?.Button.Id, target?.After ?? true);
        AnimateDrop(pins.Select(item => item.Id).ToArray(), screen, preview);
        e.Effects = effect;
    }

    private void AnimateDrop(IReadOnlyList<string> ids, Point screen, DragPreviewPose? preview)
    {
        if (!SystemParameters.ClientAreaAnimation)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, async () =>
        {
            if (_sessionClosing)
                return;
            foreach (var item in _buttons.Where(button => ids.Contains(button.Id, DockLayout.Keys)).ToArray())
            {
                var usesPreview = preview is not null && DockLayout.Keys.Equals(item.Id, ids[0]);
                if (item.Icon.Child is Image { Source: null } icon)
                {
                    if (usesPreview)
                        icon.Source = preview!.Value.Icon;
                    else if (item.IconReady is { } ready)
                        await ready;
                }
                if (_sessionClosing || !_buttons.Contains(item))
                    continue;
                var bounds = IconBounds(item);
                if (bounds.IsEmpty)
                    continue;
                var from = Surface.PointFromScreen(usesPreview ? preview!.Value.Center : screen);
                var center = Surface.PointFromScreen(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
                item.Arrival.BeginAnimation(TranslateTransform.XProperty, DropAnimation(from.X - center.X, 0, 345));
                item.Arrival.BeginAnimation(TranslateTransform.YProperty, DropAnimation(Math.Min(from.Y - center.Y, -25), 0, 345));
                var settle = new DoubleAnimationUsingKeyFrames
                {
                    FillBehavior = FillBehavior.Stop,
                    KeyFrames =
                    {
                        new DiscreteDoubleKeyFrame(DragPreviewPose.Scale, TimeSpan.Zero),
                        new EasingDoubleKeyFrame(.92, TimeSpan.FromMilliseconds(255), new CubicEase { EasingMode = EasingMode.EaseOut }),
                        new EasingDoubleKeyFrame(1, TimeSpan.FromMilliseconds(345), new CubicEase { EasingMode = EasingMode.EaseOut }),
                    },
                };
                item.ArrivalScale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
                item.ArrivalScale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
            }
        });
    }

    private static DoubleAnimation DropAnimation(double from, double to, double milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };

    private static IEnumerable<string> DraggedFiles(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop, autoConvert: false) &&
        data.GetData(DataFormats.FileDrop, autoConvert: false) is string[] files ? files : [];

    private DragDropEffects PinDropEffect(DragDropEffects allowed) =>
        allowed & (_session.DraggedApp is not null ? DragDropEffects.Link : DragDropEffects.Copy);

    private void EndDrag()
    {
        _session.DragPreview.Hide(this);
        _reorderDock?.ShowDropMarker(null);
        _reorderDock = null;
        if (_dragSource is { } source)
            source.Icon.Opacity = 1;
        _dragSource = null;
        _dragging = false;
        ShowDropMarker(null);
        ClearValue(CursorProperty);
        if (Mouse.Captured == Surface)
            Surface.ReleaseMouseCapture();
    }

    private void OnDockKeyDown(object sender, KeyEventArgs e)
    {
        if (_dragging && e.Key == Key.Escape)
        {
            EndDrag();
            e.Handled = true;
            return;
        }
        var index = _buttons.FindIndex(button => button.Button.IsKeyboardFocusWithin);
        if (index < 0)
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key is Key.Left or Key.Right &&
            _buttons[index] is { Control: DockControl.App } source)
        {
            var after = e.Key == Key.Right;
            var next = index + (after ? 1 : -1);
            if (next >= 0 && next < _buttons.Count && _buttons[next] is { Control: DockControl.App } anchor)
                _session.MoveApp(source.Id, anchor.Id, after, VisibleAppIds);
            e.Handled = true;
            return;
        }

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
        var speed = double.IsNaN(_pointerX) ? 16 : 25;
        var fraction = 1 - Math.Exp(-speed * Math.Clamp(elapsed, 0, .05));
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
        index > 0 && (_buttons[index].Control is DockControl.Windows or DockControl.Options ||
            (_buttons[index - 1].Control == DockControl.Start && _buttons[index].Control == DockControl.App));

    private bool DrawFrame(double fraction)
    {
        var design = _session.Preferences;
        var magnification = design.Magnification / 100.0;
        var tracking = !double.IsNaN(_pointerX) && SystemParameters.ClientAreaAnimation && magnification > 0;
        if (tracking)
            _hoverAnchorX = _pointerX;
        var moving = false;
        var extraWidth = 0.0;
        var leftExpansion = 0.0;
        for (var index = 0; index < _buttons.Count; index++)
        {
            var button = _buttons[index];
            var center = BaseLeft(index) + ButtonWidth / 2;
            var distance = (_pointerX - center) / (Pitch * 1.05);
            var target = tracking ? Math.Exp(-distance * distance) : 0;
            var next = button.Weight + (target - button.Weight) * fraction;
            if (Math.Abs(target - next) < .002)
                next = target;
            moving |= next != target;
            button.Weight = next;
            var expansion = next * ExpansionAtCenter;
            extraWidth += expansion;
            leftExpansion += expansion * Math.Clamp((_hoverAnchorX - center) / Pitch + .5, 0, 1);
        }

        HitArea.Width = PlateWidth + extraWidth;
        var margin = (Width - PlateWidth) / 2;
        var shift = Math.Clamp(-leftExpansion, -margin, Math.Max(-margin, margin - extraWidth));
        Canvas.SetLeft(HitArea, margin + shift);
        for (var index = 0; index < _buttons.Count; index++)
        {
            var button = _buttons[index];
            var extra = button.Weight * ExpansionAtCenter;
            var baseLeft = BaseLeft(index);
            Canvas.SetLeft(button.Button, baseLeft);
            button.Shift.X = shift + extra / 2;
            if (button.Control == DockControl.Options)
            {
                Canvas.SetLeft(OptionsDivider, baseLeft + shift - (_session.Preferences.Spacing + GroupGap) / 2);
                Canvas.SetTop(OptionsDivider, 54 + (button.Button.Height - OptionsDivider.Height) / 2);
            }
            button.Scale.ScaleX = button.Scale.ScaleY = 1 + magnification * button.Weight;
            button.Lift.Y = -7 * magnification * button.Weight;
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
        if (_dragSource is not null)
            EndDrag();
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

    private sealed record AppSlot(string Id, PinnedApp? Pin, DesktopWindow? Window);

    private sealed record DockButton(string Id, PinnedApp? App, Func<DesktopWindow, bool> Matches, DockControl Control,
        Border Icon, Button Button, Border Indicator, TranslateTransform Shift,
        ScaleTransform Scale, TranslateTransform Lift, TranslateTransform Arrival, ScaleTransform ArrivalScale, TranslateTransform GapShift)
    {
        public Task? IconReady { get; set; }
        public double Weight { get; set; }
        public bool IsSwitcher => Control == DockControl.Windows;
    }
}

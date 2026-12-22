using System.Windows;
using System.Windows.Threading;

namespace Iris.Dock;

internal sealed class DockSession : IDisposable
{
    private readonly Dictionary<string, DockWindow> _docks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TopBarWindow> _topBars = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _trayPosition = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _topBarStatus = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly MinimizeEvents _windowEvents;
    private readonly WindowsKeyTap _windowsKey;
    private readonly System.Windows.Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon _trayIcon;
    private readonly IReadOnlyList<PinnedApp> _defaults = PinnedApp.CreateDefaults();
    private DockLayout _layout;
    private readonly AppUsage _usage = new();
    private bool _layoutNeedsSave;
    private DockOptions? _options;
    private AppLauncher? _launcher;
    private TopBarAnchor? _closedLauncherAnchor;
    private long _launcherClosedAt;
    private TaskbarReplacement? _replacement;
    private bool _ownsTaskbars;
    private bool _disposed;
    private bool _topBarRefreshQueued;

    public DockSession()
    {
        _layout = DockLayout.Load(_defaults);
        PinnedApps = ResolvePins();
        _windowEvents = new MinimizeEvents((handle, minimize) => Application.Current.Dispatcher.BeginInvoke(
            DispatcherPriority.Input, () =>
            {
                if (!_disposed)
                    ForWindow(handle)?.OnSystemTransition(handle, minimize);
            }), handle => ActiveWindow = handle);
        _windowsKey = new WindowsKeyTap(Application.Current.Dispatcher, () => _ownsTaskbars, OnWindowsKey);
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Opções do Íris", null, (_, _) => ShowOptions());
        menu.Items.Add("Fechar Íris Dock", null, (_, _) => Exit());
        using var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/iris.ico")).Stream;
        using var sourceIcon = new System.Drawing.Icon(iconStream, 16, 16);
        _trayIcon = (System.Drawing.Icon)sourceIcon.Clone();
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Text = "Íris Dock",
            Icon = _trayIcon,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ShowOptions();
        _refresh.Tick += (_, _) => Refresh();
        _trayPosition.Tick += (_, _) => PositionAboveTray();
        _topBarStatus.Tick += (_, _) => RefreshTopBarStatus();
    }

    public nint ActiveWindow { get; private set; }
    public bool IsReplacingTaskbar => _replacement is not null;
    public DockPreferences Preferences { get; private set; } = DockPreferences.Load();
    public IReadOnlyList<PinnedApp> PinnedApps { get; private set; }
    public IReadOnlyList<string> AppOrder => _layout.Order;

    public string IdForWindow(DesktopWindow window) =>
        _defaults.FirstOrDefault(app => app.Matches(window))?.Id ?? DockPin.IdFor(window.AppKey);

    public DockPin? PinForWindow(DesktopWindow window) => DockPin.FromWindow(window, _defaults);

    public void RecordUse(PinnedApp app) =>
        _usage.Record(app.Id, _layout.Pins.FirstOrDefault(pin => DockLayout.Keys.Equals(pin.Id, app.Id)) ??
            _usage.Find(app.Id)?.Link ?? new DockPin(app.Id));

    public void RecordUse(DesktopWindow window) => _usage.Record(IdForWindow(window), PinForWindow(window));

    public void RecordUse(InstalledApp app) => _usage.Record("shell:" + app.Id);

    public void TogglePin(DockPin pin, IEnumerable<string> visible) =>
        SetLayout(_layout.Toggle(pin, visible.Concat(VisibleAppIds())));

    public void MoveApp(string source, string anchor, bool after, IEnumerable<string> visible) =>
        SetLayout(_layout.Move(source, anchor, after, visible.Concat(VisibleAppIds())));

    private IEnumerable<string> VisibleAppIds() => _docks.Values.SelectMany(dock => dock.VisibleAppIds);

    private PinnedApp[] ResolvePins() => _layout.Pins.Select(pin => pin.Resolve(_defaults)).OfType<PinnedApp>().ToArray();

    private void SetLayout(DockLayout layout)
    {
        if (_layout == layout)
            return;

        var pinsChanged = _layout.Pins != layout.Pins;
        _layout = layout;
        if (pinsChanged)
            PinnedApps = ResolvePins();

        _layoutNeedsSave = !_layout.Save();
        var snapshot = Capture();
        foreach (var dock in _docks.Values)
        {
            dock.RefreshIndicators(snapshot);
            if (_layoutNeedsSave)
                dock.Notify("Não foi possível salvar a disposição do dock.");
        }
    }

    public void ShowOptions()
    {
        _launcher?.Close();
        if (_options is not null)
        {
            _options.Activate();
            return;
        }

        var icons = (ForWindow(DesktopWindows.Foreground) ?? _docks.Values.FirstOrDefault())?.PreviewIcons() ?? [];
        var options = new DockOptions(Preferences, ApplyPreferences, icons, DisplayMonitor.All(), TopBarState);
        _options = options;
        options.Closed += (_, _) => _options = null;
        options.ShowDialog();
    }

    private void ApplyPreferences(DockPreferences preferences)
    {
        Preferences = preferences;
        foreach (var dock in _docks.Values)
            dock.UpdateAppearance();
        SyncTopBars(DisplayMonitor.All(), Capture());
        if (preferences.ReplaceTaskbar && _replacement is null)
            _ = StartReplacement();
        else if (!preferences.ReplaceTaskbar && _replacement is not null)
            StopReplacement();

        if (!preferences.Save())
            foreach (var dock in _docks.Values)
                dock.Notify("As opções foram aplicadas apenas nesta sessão.");
    }

    private void OnWindowsKey(nint origin)
    {
        if (_ownsTaskbars && ForWindow(origin) is { } dock)
            ToggleLauncher(dock);
    }

    public void ToggleLauncher(DockWindow dock, TopBarAnchor? topAnchor = null)
    {
        if (_disposed)
            return;
        if (_launcher is { } previous)
        {
            var sameButton = previous.OpenedFrom(dock, topAnchor);
            previous.Close();
            if (sameButton)
                return;
        }
        // A click on the dock can deactivate the panel before its click handler runs.
        else if (_closedLauncherAnchor == topAnchor && Environment.TickCount64 - _launcherClosedAt < 220)
            return;

        var showApps = topAnchor is null or { Section: LauncherSection.Apps };
        var launcher = new AppLauncher(dock, showApps ? LauncherEntries(dock) : [],
            showApps ? InstalledApps.ReadAsync() : null, _usage, Preferences, topAnchor);
        _launcher = launcher;
        launcher.Closed += (_, _) =>
        {
            _launcher = null;
            _closedLauncherAnchor = topAnchor;
            _launcherClosedAt = Environment.TickCount64;
        };
        launcher.PrepareGlass();
        launcher.Show();
        launcher.Activate();
    }

    private LauncherEntry[] LauncherEntries(DockWindow dock)
    {
        var snapshot = Capture();
        System.Windows.Media.ImageSource? FindIcon(string id) => dock.LauncherIcon(id) ??
            _docks.Values.Select(other => other.LauncherIcon(id)).OfType<System.Windows.Media.ImageSource>().FirstOrDefault();
        var pins = PinnedApps.Select(app => new LauncherEntry(app.Id, app.Name, "Fixado",
            () => dock.OpenLauncherPin(app), FindIcon(app.Id), RegisteredId: app.ShellAppId, Executable: app.LaunchTarget));
        var running = snapshot.Windows.Where(window => !PinnedApps.Any(app => app.Matches(window)))
            .DistinctBy(IdForWindow, DockLayout.Keys)
            .Select(window => new LauncherEntry(IdForWindow(window), window.MainProcess, "Aberto",
                () => dock.OpenLauncherWindow(window), FindIcon(IdForWindow(window)),
                RegisteredId: window.PackageAppId ?? window.AppId, Executable: window.Executable));
        var used = _usage.Links.Select(pin => pin.Resolve(_defaults)).OfType<PinnedApp>()
            .Select(app => new LauncherEntry(app.Id, app.Name, "", () => dock.OpenLauncherPin(app),
                ShellIcon: new Lazy<Task<System.Windows.Media.ImageSource?>>(() => ShellIcons.LoadAsync(app, null)),
                RegisteredId: app.ShellAppId, Executable: app.LaunchTarget));
        return pins.Concat(running).Concat(used).DistinctBy(entry => entry.Id, DockLayout.Keys).ToArray();
    }

    public void Start()
    {
        Refresh();
        _tray.Visible = true;
        _refresh.Start();
        _trayPosition.Start();
        if (Preferences.ReplaceTaskbar)
            _ = StartReplacement();
    }

    public DockWindow? ForWindow(nint window)
    {
        var monitor = DisplayMonitor.HandleForWindow(window);
        return _docks.Values.FirstOrDefault(dock => dock.MonitorHandle == monitor);
    }

    private void PositionAboveTray()
    {
        var visible = TaskbarReplacement.VisibleTrayBounds();
        foreach (var dock in _docks.Values)
            dock.PositionAboveTray(visible);
    }

    private void RefreshTopBarStatus()
    {
        var bars = _topBars.Values.Where(bar => bar.IsVisible).ToArray();
        if (bars.Length == 0)
        {
            _topBarStatus.Stop();
            return;
        }
        var (label, glyph, status) = TopBarWindow.ReadNetworkStatus();
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        var charge = power.BatteryChargeStatus;
        var batteryPercent = power.BatteryLifePercent;
        var hasBattery = charge != System.Windows.Forms.BatteryChargeStatus.Unknown &&
            (charge & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0 && batteryPercent >= 0;
        foreach (var bar in bars)
            bar.UpdateStatus(label, glyph, status, hasBattery, batteryPercent);
        _topBarStatus.Start();
    }

    public DesktopSnapshot Capture()
    {
        var snapshot = DesktopWindows.Capture();
        if (snapshot.Windows.Any(window => window.Handle == snapshot.Foreground))
            ActiveWindow = snapshot.Foreground;
        else if (!snapshot.Windows.Any(window => window.Handle == ActiveWindow))
            ActiveWindow = 0;
        return snapshot;
    }

    private void Refresh()
    {
        if (_replacement is { IsRunning: false })
            StopReplacement();

        var monitors = DisplayMonitor.All();
        if (monitors.Count == 0)
            return;

        foreach (var old in _docks.Keys.Except(monitors.Select(monitor => monitor.Device), StringComparer.OrdinalIgnoreCase).ToArray())
        {
            var dock = _docks[old];
            _docks.Remove(old);
            if (_launcher?.Dock == dock)
                _launcher.Close();
            dock.CloseForSession();
        }
        foreach (var monitor in monitors)
        {
            if (_docks.TryGetValue(monitor.Device, out var dock))
            {
                dock.UpdateMonitor(monitor);
                continue;
            }

            dock = new DockWindow(this, monitor);
            _docks.Add(monitor.Device, dock);
            dock.Show();
            if (_ownsTaskbars)
                dock.ReserveForReplacement();
        }

        var snapshot = Capture();
        SyncTopBars(monitors, snapshot);
        foreach (var dock in _docks.Values)
            dock.RefreshIndicators(snapshot);
    }

    internal void CloseLauncherAt(TopBarWindow bar)
    {
        if (_launcher?.TopBar == bar)
            _launcher.Close();
    }

    internal void QueueTopBarRefresh()
    {
        if (_disposed || _topBarRefreshQueued)
            return;
        _topBarRefreshQueued = true;
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _topBarRefreshQueued = false;
            if (!_disposed)
                SyncTopBars(DisplayMonitor.All(), Capture());
        });
    }

    private void SyncTopBars(IReadOnlyList<DisplayMonitor> monitors, DesktopSnapshot snapshot)
    {
        var visibilityChanged = false;
        var enabled = monitors.Where(monitor => Preferences.ShowsTopBarOn(monitor) && _docks.ContainsKey(monitor.Device)).ToArray();
        foreach (var removed in _topBars.Keys.Except(enabled.Select(monitor => monitor.Device), StringComparer.OrdinalIgnoreCase).ToArray())
        {
            var bar = _topBars[removed];
            _topBars.Remove(removed);
            bar.Close();
            visibilityChanged = true;
        }
        if (enabled.Length == 0)
        {
            _topBarStatus.Stop();
            _options?.UpdateMonitorHints();
            return;
        }

        var visibleApps = snapshot.Windows.Where(window => !DesktopWindows.IsMinimized(window.Handle))
            .GroupBy(window => DisplayMonitor.HandleForWindow(window.Handle))
            .ToDictionary(monitor => monitor.Key, monitor => monitor.First());
        foreach (var monitor in enabled)
        {
            if (!_topBars.TryGetValue(monitor.Device, out var bar))
            {
                bar = new TopBarWindow(this, _docks[monitor.Device], monitor);
                _topBars.Add(monitor.Device, bar);
            }
            var app = visibleApps.GetValueOrDefault(monitor.Handle);
            var fullScreen = DesktopWindows.IsFullScreen(snapshot.Foreground, monitor.Bounds) ||
                (app is not null && DesktopWindows.IsFullScreen(app.Handle, monitor.Bounds));
            var title = app is null ? "Área de trabalho" :
                _defaults.FirstOrDefault(pin => pin.Matches(app))?.Name ?? app.Title;
            var wasVisible = bar.IsVisible;
            bar.UpdateMonitor(monitor, title, fullScreen);
            visibilityChanged |= wasVisible != bar.IsVisible;
        }
        if (visibilityChanged)
            RefreshTopBarStatus();
        _options?.UpdateMonitorHints();
    }

    private TopBarVisibility TopBarState(DisplayMonitor monitor)
    {
        if (!Preferences.ShowsTopBarOn(monitor))
            return TopBarVisibility.Off;
        if (!_topBars.TryGetValue(monitor.Device, out var bar))
            return TopBarVisibility.Waiting;
        if (bar.SuppressedByFullScreen)
            return TopBarVisibility.FullScreen;
        return bar.IsVisible ? TopBarVisibility.Visible : TopBarVisibility.Waiting;
    }

    public async Task ToggleReplacement()
    {
        if (_replacement is null)
            await StartReplacement();
        else
            StopReplacement();
    }

    private async Task StartReplacement()
    {
        if (_disposed || _replacement is not null)
            return;

        var replacement = TaskbarReplacement.Start();
        if (replacement is null)
        {
            NotifyReplacementFailed();
            return;
        }

        _replacement = replacement;
        for (var attempt = 0; attempt < 40 && replacement.IsRunning && !replacement.IsReady; attempt++)
            await Task.Delay(100);

        if (_replacement != replacement)
            return;
        if (!replacement.IsReady)
        {
            StopReplacement();
            NotifyReplacementFailed();
            return;
        }

        _ownsTaskbars = true;
        foreach (var dock in _docks.Values)
            dock.ReserveForReplacement();
    }

    private void StopReplacement()
    {
        var replacement = _replacement;
        _replacement = null;
        _ownsTaskbars = false;
        foreach (var dock in _docks.Values)
            dock.ReleaseReplacementReservation();
        replacement?.Dispose();
    }

    private void NotifyReplacementFailed()
    {
        foreach (var dock in _docks.Values)
            dock.Notify("Não foi possível assumir as barras do Windows.");
    }

    public void Exit()
    {
        Dispose();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_layoutNeedsSave)
            _layout.Save();
        _refresh.Stop();
        _trayPosition.Stop();
        _topBarStatus.Stop();
        _windowEvents.Dispose();
        _windowsKey.Dispose();
        _launcher?.Close();
        _options?.Close();
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Dispose();
        _trayIcon.Dispose();
        foreach (var bar in _topBars.Values)
            bar.Close();
        _topBars.Clear();
        foreach (var dock in _docks.Values.ToArray())
            dock.CloseForSession();
        _docks.Clear();
        StopReplacement();
    }
}

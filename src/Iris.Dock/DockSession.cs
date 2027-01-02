using System.IO;
using System.Windows;
using System.Windows.Media;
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
    private readonly SearchHotKey _searchHotKey;
    private readonly System.Windows.Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon _trayIcon;
    private readonly IReadOnlyList<PinnedApp> _defaults = PinnedApp.CreateDefaults();
    private DockLayout _layout;
    private readonly AppUsage _usage = new();
    internal DockDragPreview DragPreview { get; } = new();
    private bool _layoutNeedsSave;
    private DockOptions? _options;
    private AppLauncher? _launcher;
    private DockWindow? _closedLauncherDock;
    private TopBarAnchor? _closedLauncherAnchor;
    private LauncherSection? _closedLauncherSection;
    private long _launcherClosedAt;
    private TaskbarReplacement? _replacement;
    private bool _ownsTaskbars;
    private bool _disposed;
    private bool _topBarRefreshQueued;
    private Action? _whenReady;

    public DockSession(DockPreferences? preferences = null, DockLayout? layout = null)
    {
        Preferences = preferences ?? DockPreferences.Load();
        _layout = layout ?? DockLayout.Load(_defaults);
        PinnedApps = ResolvePins();
        _windowEvents = new MinimizeEvents((handle, minimize) => Application.Current.Dispatcher.BeginInvoke(
            DispatcherPriority.Input, () =>
            {
                if (!_disposed)
                    ForWindow(handle)?.OnSystemTransition(handle, minimize);
            }), handle => { ActiveWindow = handle; QueueTopBarRefresh(); });
        _windowsKey = new WindowsKeyTap(Application.Current.Dispatcher, () => _ownsTaskbars, OnWindowsKey);
        _searchHotKey = new SearchHotKey(OpenSearchFromHotKey);
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Opções do Íris", null, (_, _) => ShowOptions());
        menu.Items.Add("Fechar Íris Dock", null, (_, _) => Exit());
        using var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/IrisDock;component/Assets/iris.ico")).Stream;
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
    public DockPreferences Preferences { get; private set; }
    public IReadOnlyList<PinnedApp> PinnedApps { get; private set; }
    public IReadOnlyList<string> AppOrder => _layout.Order;
    internal DockPin? DraggedApp { get; private set; }

    public string IdForWindow(DesktopWindow window) =>
        _defaults.FirstOrDefault(app => app.Matches(window))?.Id ?? DockPin.IdFor(window.AppKey);

    public DockPin? PinForWindow(DesktopWindow window) => DockPin.FromWindow(window, _defaults);

    internal DockPin PinForInstalled(InstalledApp installed)
    {
        var executable = DockPin.IsExecutable(installed.Executable) ? installed.Executable : null;
        if (DefaultPin(executable, installed.Id) is { } standard)
            return standard;
        if (installed.Id.Contains('!'))
            return new DockPin(DockPin.IdFor(installed.Id), installed.Name, PackageId: installed.Id);
        return new DockPin(DockPin.IdFor(executable ?? "shell:" + installed.Id), installed.Name,
            executable, RegisteredId: installed.Id);
    }

    internal DockPin? PinForPath(string path)
    {
        if (!DockPin.IsDroppable(path) || !File.Exists(path))
            return null;
        path = Path.GetFullPath(path);
        if (DockLayout.Keys.Equals(path, Environment.ProcessPath))
            return null;
        var shortcut = DockPin.IsShortcut(path);
        var executable = shortcut ? DockShortcut.ReadExecutable(path) : path;
        if (executable is not null && DockLayout.Keys.Equals(executable, Environment.ProcessPath))
            return null;
        var name = Path.GetFileNameWithoutExtension(path);
        return DefaultPin(executable) is { } standard
            ? standard
            : new DockPin(DockPin.IdFor(executable ?? path), name, executable, Shortcut: shortcut ? path : null);
    }

    private DockPin? DefaultPin(string? executable, string? registeredId = null) =>
        _defaults.FirstOrDefault(app => (executable is not null && DockLayout.Keys.Equals(app.LaunchTarget, executable)) ||
            (registeredId is not null && DockLayout.Keys.Equals(app.ShellAppId, registeredId))) is { } app
            ? new DockPin(app.Id) : null;

    internal bool DragApp(UIElement source, DockPin pin, ImageSource? icon, Task<ImageSource?>? iconTask)
    {
        DraggedApp = pin;
        void Track(object sender, GiveFeedbackEventArgs e) => UpdatePreview();
        void UpdatePreview()
        {
            var mouse = System.Windows.Forms.Cursor.Position;
            var image = icon ?? (iconTask is { IsCompletedSuccessfully: true } ? iconTask.Result : null);
            DragPreview.Move(source, new Point(mouse.X, mouse.Y), image, Preferences.IconSize);
        }
        source.GiveFeedback += Track;
        try
        {
            UpdatePreview();
            var data = new DataObject("IrisDock.App", "");
            return DragDrop.DoDragDrop(source, data, DragDropEffects.Link) == DragDropEffects.Link;
        }
        finally
        {
            source.GiveFeedback -= Track;
            DraggedApp = null;
            DragPreview.Hide(source);
        }
    }

    public void RecordUse(PinnedApp app) =>
        _usage.Record(app.Id, _layout.Pins.FirstOrDefault(pin => DockLayout.Keys.Equals(pin.Id, app.Id)) ??
            _usage.Find(app.Id)?.Link ?? new DockPin(app.Id));

    public void RecordUse(DesktopWindow window) => _usage.Record(IdForWindow(window), PinForWindow(window));

    public void RecordUse(InstalledApp app) => _usage.Record("shell:" + app.Id);

    internal void SetPinned(DockPin pin, bool pinned) =>
        SetLayout(pinned ? _layout.Pin(pin, VisibleAppIds()) : _layout.Unpin(pin.Id));

    public void MoveApp(string source, string anchor, bool after, IEnumerable<string> visible) =>
        SetLayout(_layout.Move(source, anchor, after, visible.Concat(VisibleAppIds())));

    internal void PinApps(IEnumerable<DockPin> pins, string? anchor, bool after)
    {
        var layout = _layout;
        var visible = VisibleAppIds().ToArray();
        foreach (var pin in pins.DistinctBy(pin => pin.Id, DockLayout.Keys))
        {
            layout = layout.Pin(pin, visible);
            if (anchor is not null)
                layout = layout.Move(pin.Id, anchor, after, visible);
            anchor = pin.Id;
            after = true;
        }
        SetLayout(layout);
    }

    private IEnumerable<string> VisibleAppIds() => _docks.Values.SelectMany(dock => dock.VisibleAppIds);

    internal DockWindow? DockForDrop(Point screen) => _docks.Values.FirstOrDefault(dock => dock.ContainsDropPoint(screen));

    private PinnedApp[] ResolvePins()
    {
        foreach (var pin in _layout.Pins)
            if (pin.Shortcut is { } path && DockPin.IsShortcut(path))
                DockShortcut.Preserve(path);
        return _layout.Pins.Select(pin => pin.Resolve(_defaults)).OfType<PinnedApp>().ToArray();
    }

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
        var options = new DockOptions(Preferences, ApplyPreferences, icons, DisplayMonitor.All(), TopBarState,
            _layout, PinnedApps, SetLayout);
        _options = options;
        options.Closed += (_, _) => _options = null;
        options.ShowDialog();
    }

    private void ApplyPreferences(DockPreferences preferences)
    {
        if (!_searchHotKey.TrySet(preferences.SearchShortcut))
        {
            preferences = preferences with { SearchShortcut = Preferences.SearchShortcut };
            NotifySearchShortcutUnavailable();
        }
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

    private void OpenSearchFromHotKey()
    {
        var dock = ForWindow(DesktopWindows.Foreground) ?? _docks.Values.FirstOrDefault(candidate => candidate.IsVisible);
        if (dock is { IsVisible: true })
            ToggleLauncher(dock, section: LauncherSection.Search);
    }

    private void NotifySearchShortcutUnavailable()
    {
        foreach (var dock in _docks.Values.Where(dock => dock.IsVisible))
            dock.Notify("O atalho da busca está em uso. Escolha outra combinação nas configurações.");
    }

    public void ToggleLauncher(DockWindow dock, TopBarAnchor? topAnchor = null, LauncherSection? section = null)
    {
        if (_disposed || _options is not null)
            return;
        if (_launcher is { } previous)
        {
            var sameButton = previous.OpenedFrom(dock, topAnchor, section);
            previous.Close();
            if (sameButton)
                return;
        }
        // A click on the dock can deactivate the panel before its click handler runs.
        else if (_closedLauncherDock == dock && _closedLauncherAnchor == topAnchor && _closedLauncherSection == section &&
            Environment.TickCount64 - _launcherClosedAt < 220)
            return;

        var showApps = (section ?? topAnchor?.Section ?? LauncherSection.Apps) is LauncherSection.Apps or LauncherSection.Search;
        var launcher = new AppLauncher(dock, showApps ? LauncherEntries(dock) : [],
            showApps ? InstalledApps.ReadAsync() : null, _usage, Preferences, topAnchor, section);
        _launcher = launcher;
        launcher.Closed += (_, _) =>
        {
            _launcher = null;
            _closedLauncherDock = dock;
            _closedLauncherAnchor = topAnchor;
            _closedLauncherSection = section;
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
            () => dock.OpenLauncherPin(app), FindIcon(app.Id), RegisteredId: app.ShellAppId, Executable: app.LaunchTarget,
            Pin: _layout.Pins.First(pin => DockLayout.Keys.Equals(pin.Id, app.Id))));
        var running = snapshot.Windows.Where(window => !PinnedApps.Any(app => app.Matches(window)))
            .DistinctBy(IdForWindow, DockLayout.Keys)
            .Select(window => new LauncherEntry(IdForWindow(window), string.IsNullOrWhiteSpace(window.Title) ? window.MainProcess : window.Title, "Aberto",
                () => dock.OpenLauncherWindow(window), FindIcon(IdForWindow(window)),
                RegisteredId: window.PackageAppId ?? window.AppId, Executable: window.Executable, Pin: PinForWindow(window)));
        var used = _usage.Links.Select(pin => (Pin: pin, App: pin.Resolve(_defaults)))
            .Where(entry => entry.App is not null)
            .Select(entry =>
            {
                var app = entry.App!;
                return new LauncherEntry(app.Id, app.Name, "", () => dock.OpenLauncherPin(app),
                    ShellIcon: new Lazy<Task<System.Windows.Media.ImageSource?>>(() => ShellIcons.LoadAsync(app, null)),
                    RegisteredId: app.ShellAppId, Executable: app.LaunchTarget, Pin: entry.Pin);
            });
        return pins.Concat(running).Concat(used).Append(new LauncherEntry("system:tasks", "Gerenciador de Tarefas — processos taskmgr", "Sistema", () => { DesktopCommands.TaskManager(); return Task.CompletedTask; })).DistinctBy(entry => entry.Id, DockLayout.Keys).ToArray();
    }

    public void Start(Action? whenReady = null)
    {
        Refresh();
        if (!_searchHotKey.TrySet(Preferences.SearchShortcut))
            NotifySearchShortcutUnavailable();
        _tray.Visible = true;
        _refresh.Start();
        _trayPosition.Start();
        if (Preferences.ReplaceTaskbar)
            _ = StartReplacement();
        _whenReady = whenReady;
        NotifyReady();
    }

    private void NotifyReady()
    {
        if (_docks.Count == 0 || _whenReady is not { } ready)
            return;
        _whenReady = null;
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (_disposed)
                return;
            if (_docks.Count > 0)
                ready();
            else
                _whenReady = ready;
        });
    }

    public DockWindow? ForWindow(nint window)
    {
        var monitor = DisplayMonitor.HandleForWindow(window);
        return _docks.Values.FirstOrDefault(dock => dock.MonitorHandle == monitor);
    }

    private void PositionAboveTray()
    {
        // Explorer can momentarily show its bar while replacement is active.
        // Keep the dock anchored through that flash instead of moving the hit targets.
        IReadOnlyList<Rect> visible = _ownsTaskbars ? [] : TaskbarReplacement.VisibleTrayBounds();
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
        var snapshot = Capture();
        foreach (var monitor in monitors)
        {
            if (_docks.TryGetValue(monitor.Device, out var dock))
            {
                dock.UpdateMonitor(monitor);
                continue;
            }

            dock = new DockWindow(this, monitor);
            _docks.Add(monitor.Device, dock);
            if (!FullScreenPolicy.ShouldSuppress(snapshot,monitor)) dock.Show();
            if (_ownsTaskbars)
                dock.ReserveForReplacement();
        }

        SyncTopBars(monitors, snapshot);
        foreach (var dock in _docks.Values)
        {
            var fullscreen = FullScreenPolicy.ShouldSuppress(snapshot, dock.Monitor);
            dock.SetGameSuppressed(fullscreen);
            dock.RefreshIndicators(snapshot);
        }
        NotifyReady();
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
            {
                var snapshot=Capture();
                SyncTopBars(DisplayMonitor.All(), snapshot);
                foreach(var dock in _docks.Values)
                    dock.SetGameSuppressed(FullScreenPolicy.ShouldSuppress(snapshot,dock.Monitor));
            }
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
            .ToDictionary(monitor => monitor.Key,
                monitor => monitor.FirstOrDefault(window => window.Handle == ActiveWindow) ?? monitor.First());
        foreach (var monitor in enabled)
        {
            if (!_topBars.TryGetValue(monitor.Device, out var bar))
            {
                bar = new TopBarWindow(this, _docks[monitor.Device], monitor);
                _topBars.Add(monitor.Device, bar);
            }
            var app = visibleApps.GetValueOrDefault(monitor.Handle);
            var fullScreen = FullScreenPolicy.ShouldSuppress(snapshot, monitor);
            var title = app is null ? "Área de trabalho" :
                _defaults.FirstOrDefault(pin => pin.Matches(app))?.Name ?? app.Title;
            var wasVisible = bar.IsVisible;
            bar.UpdateMonitor(monitor, app, title, fullScreen);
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
        PositionAboveTray();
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

    internal void OpenAudio(DockWindow dock)
    {
        _launcher?.Close();
        var launcher = new AppLauncher(dock, [], null, _usage, Preferences, section: LauncherSection.Audio);
        _launcher = launcher;
        launcher.Closed += (_, _) => { if (_launcher == launcher) _launcher = null; };
        launcher.Show(); launcher.Activate();
    }

    public void Exit()
    {
        RecoveryPolicy.SetClosed(true);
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
        _searchHotKey.Dispose();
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
        DragPreview.Dispose();
        StopReplacement();
    }
}

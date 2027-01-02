using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Iris.Dock;

internal sealed record LauncherEntry(string Id, string Name, string Section, Func<Task> Open,
    ImageSource? Icon = null, Lazy<Task<ImageSource?>>? ShellIcon = null,
    string? RegisteredId = null, string? Executable = null, DockPin? Pin = null);

internal enum LauncherSection { Apps, Search, Network, Audio, Controls }
internal enum SearchFilter { All, Apps, Files, Folders }

internal sealed record TopBarAnchor(TopBarWindow Bar, FrameworkElement Button, LauncherSection Section);

public partial class AppLauncher : Window
{
    private readonly DockWindow _dock;
    private readonly LauncherEntry[] _immediate;
    private readonly AppUsage _usage;
    private readonly DockPreferences _design;
    private readonly Func<string, SearchFilter, Task<FileSearchResult[]>> _readFiles;
    private readonly TopBarAnchor? _topAnchor;
    private readonly LauncherSection? _section;
    private LauncherSection Section => _section ?? _topAnchor?.Section ?? LauncherSection.Apps;
    private bool ShowsApps => Section is LauncherSection.Apps or LauncherSection.Search;
    private bool SearchExpanded => Section == LauncherSection.Search && Query.Text.Trim().Length > 0;
    private Rect _panelBounds = Rect.Empty;
    private LauncherEntry[] _installed = [];
    private LauncherEntry[] _entries;
    private readonly ObservableCollection<LauncherEntry> _results = [];
    private SearchFilter _filter;
    private string? _searchQuery;
    private string? _location;
    private string? _locationType;
    private FileSearchResult[] _files = [];
    private bool _searchingFiles;
    private bool _selectionMoved;
    private int _searchVersion;
    private int _indexVersion = -1;
    private bool _closed;
    private bool _opening;
    private bool _confirmingPowerAction;
    private LauncherEntry? _pressedResult;
    private Point _pressPosition;
    private bool _draggingResult;
    private ContextMenu? _resultMenu;

    internal DockWindow Dock => _dock;
    internal TopBarWindow? TopBar => _topAnchor?.Bar;
    internal bool OpenedFrom(DockWindow dock, TopBarAnchor? anchor, LauncherSection? section = null) =>
        _dock == dock && _topAnchor == anchor && Section == (section ?? anchor?.Section ?? LauncherSection.Apps);

    internal AppLauncher(DockWindow dock, LauncherEntry[] immediate, Task<IReadOnlyList<InstalledApp>>? installed, AppUsage usage,
        DockPreferences design, TopBarAnchor? topAnchor = null, LauncherSection? section = null,
        Func<string, SearchFilter, Task<FileSearchResult[]>>? readFiles = null)
    {
        _dock = dock;
        _immediate = immediate;
        _entries = immediate;
        _usage = usage;
        _design = design;
        _readFiles = readFiles ?? SearchActions.FilesAsync;
        _topAnchor = topAnchor;
        _section = section;
        InitializeComponent();
        ConfigureSection();
        MixerSection.Visibility = Section == LauncherSection.Audio ? Visibility.Visible : Visibility.Collapsed;
        InitializeGlass();
        if (Section != LauncherSection.Search)
            InitializeSystemControls();
        if (ShowsApps)
        {
            Results.ItemsSource = _results;
            UpdateResults();
        }
        SourceInitialized += (_, _) =>
        {
            DesktopWindows.MarkAsToolWindow(new WindowInteropHelper(this).Handle);
            PositionNearDock();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionNearDock);
        Loaded += async (_, _) =>
        {
            PositionNearDock();
            if (Section == LauncherSection.Audio)
                OutputToggle.Focus();
            else if (ShowsApps)
                Query.Focus();
            else
                ControlScroll.Focus();
            if (SystemParameters.ClientAreaAnimation)
            {
                var duration = TimeSpan.FromMilliseconds(165);
                Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
                PanelOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, duration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
            }
            if (installed is null)
                return;
            var apps = await installed;
            if (_closed)
                return;
            _installed = apps.Select(app => new LauncherEntry("shell:" + app.Id, app.Name, "",
                () => _dock.OpenInstalledApp(app),
                ShellIcon: new Lazy<Task<ImageSource?>>(() => ShellIcons.LoadAsync(null, null, app)),
                RegisteredId: app.Id, Executable: app.Executable, Pin: _dock.PinForInstalled(app))).ToArray();
            _entries = MergeRegisteredApps();
            UpdateResults();
        };
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_closed && !IsActive && !_changingRadio && !_draggingResult && !_confirmingPowerAction &&
                _resultMenu is not { IsOpen: true })
                Close();
        });
        Closed += (_, _) => _closed = true;
        PreviewKeyDown += OnLauncherKey;
    }

    private void ConfigureSection()
    {
        if (Section == LauncherSection.Apps)
            return;
        if (Section == LauncherSection.Search)
        {
            Title = "Buscar apps, arquivos e pastas";
            AppsHeading.Visibility = ControlCard.Visibility = Visibility.Collapsed;
            AppsWidth.Width = new GridLength(1, GridUnitType.Star);
            SeparatorWidth.Width = ControlsWidth.Width = new GridLength(0);
            LauncherContent.Margin = new Thickness(9);
            MinWidth = 200;
            MinHeight = 58;
            return;
        }
        AppsColumn.Visibility = Visibility.Collapsed;
        AppsWidth.Width = SeparatorWidth.Width = new GridLength(0);
        MinWidth = 240;
        MinHeight = 125;
        ControlCard.BorderThickness = new Thickness(0);
        ControlCard.Background = Brushes.Transparent;
        ControlCard.Padding = new Thickness(0);
        var network = Section == LauncherSection.Network;
        var audio = Section == LauncherSection.Audio;
        Title = ControlsHeading.Text = Section switch
        {
            LauncherSection.Network => "Rede",
            LauncherSection.Audio => "Áudio",
            _ => "Controles do sistema",
        };
        NetworkStatus.Visibility = network ? Visibility.Visible : Visibility.Collapsed;
        if (network)
            NetworkStatus.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ToolTip))
            {
                Source = _topAnchor!.Button,
            });
        VolumeCard.Visibility = network ? Visibility.Collapsed : Visibility.Visible;
        BrightnessCard.Visibility = IrisOptions.Visibility = PowerControls.Visibility = Section == LauncherSection.Controls
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PositionNearDock()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0 || _closed)
            return;
        var (anchor, work) = _topAnchor is { } topBar ? topBar.Bar.PopupPlacement(topBar.Button) : _dock.LauncherPlacement();
        var dpi = VisualTreeHelper.GetDpi(this);
        var maxWidth = Section switch
        {
            LauncherSection.Apps => 624,
            LauncherSection.Search => 400,
            _ => 304,
        };
        Width = Math.Clamp((work.Width - 20) / dpi.DpiScaleX, MinWidth, maxWidth);
        var room = _topAnchor is null ? anchor.Y - work.Top : work.Bottom - anchor.Y;
        var maxHeight = Section switch
        {
            LauncherSection.Search => SearchExpanded ? 318 : 58,
            LauncherSection.Network => 190,
            LauncherSection.Audio => 580,
            LauncherSection.Controls => 440,
            _ => 400,
        };
        Height = Math.Clamp((room - 24) / dpi.DpiScaleY, MinHeight, maxHeight);
        var left = Math.Clamp(anchor.X - Width * dpi.DpiScaleX / 2, work.Left,
            Math.Max(work.Left, work.Right - Width * dpi.DpiScaleX));
        var top = _topAnchor is null ? Math.Max(work.Top, anchor.Y - Height * dpi.DpiScaleY - 9)
            : Math.Clamp(anchor.Y + 9, work.Top, Math.Max(work.Top, work.Bottom - Height * dpi.DpiScaleY));
        _panelBounds = new Rect(Math.Round(left), Math.Round(top),
            Math.Round(Width * dpi.DpiScaleX), Math.Round(Height * dpi.DpiScaleY));
        DisplayMonitor.MoveWindow(h, (int)_panelBounds.X, (int)_panelBounds.Y);
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (Results is not null)
        {
            UpdateResults();
            if (Section == LauncherSection.Search)
                PositionNearDock();
        }
    }

    private void UpdateResults()
    {
        var query = Query.Text.Trim();
        var newQuery = !string.Equals(query, _searchQuery, StringComparison.Ordinal);
        if (newQuery)
        {
            _searchQuery = query;
            _location = query.Length == 0 ? null : SearchActions.ResolveLocation(query);
            _locationType = _location switch
            {
                null => null,
                string path when path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) => "Configuração",
                string path when path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || Directory.Exists(path) => "Pasta",
                _ => "Arquivo",
            };
            _files = [];
            _searchVersion++;
            _searchingFiles = false;
            _selectionMoved = false;
        }
        if (query.Length >= 2 && _location is null && _filter != SearchFilter.Apps && !_searchingFiles && _indexVersion != _searchVersion)
        {
            _indexVersion = _searchVersion;
            _searchingFiles = true;
            _ = ReadFileResults(query, _filter, _searchVersion);
        }
        ShowResults(query);
    }

    private void ShowResults(string query)
    {
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchFilters.Visibility = query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExplorerSearch.Visibility = query.Length > 0 && _filter != SearchFilter.Apps
            ? Visibility.Visible : Visibility.Collapsed;
        var searchOnly = Section == LauncherSection.Search;
        if (searchOnly)
        {
            Results.Visibility = SearchExpanded ? Visibility.Visible : Visibility.Collapsed;
            SearchRow.Margin = SearchExpanded ? new Thickness(0, 0, 0, 8) : new Thickness(0);
        }
        var frequent = !searchOnly && query.Length == 0 ? _entries
            .Select(app => (App: app, Rank: Rank(app)))
            .Where(item => item.Rank.Count > 0)
            .OrderByDescending(item => item.Rank.Count)
            .ThenByDescending(item => item.Rank.LastUsed)
            .DistinctBy(item => item.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(5).Select(item => item.App with { Section = "Frequente" }).ToArray() : [];
        UsageHeading.Visibility = frequent.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var selection = _selectionMoved ? (Results.SelectedItem as LauncherEntry)?.Id : null;
        var matches = query.Length == 0
            ? searchOnly ? [] : frequent.Concat(_entries).DistinctBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()
            : SearchMatches(query);
        _results.Clear();
        foreach (var app in matches)
            _results.Add(app);
        Results.IsTabStop = _results.Count > 0;
        Empty.Visibility = _results.Count == 0 && (!searchOnly || SearchExpanded) ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = query.Length == 0 ? "Nenhum aplicativo encontrado." :
            _searchingFiles && _filter != SearchFilter.Apps ? "Consultando o índice do Windows…" : "Nenhum resultado encontrado.";
        Results.SelectedItem = selection is null ? _results.FirstOrDefault() :
            _results.FirstOrDefault(entry => DockLayout.Keys.Equals(entry.Id, selection)) ?? _results.FirstOrDefault();
    }

    private LauncherEntry[] SearchMatches(string query)
    {
        var apps = _filter is SearchFilter.All or SearchFilter.Apps
            ? _entries.DistinctBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(app => app with { Section = app.Section == "Sistema" ? "Sistema" : "App" })
            : Enumerable.Empty<LauncherEntry>();
        var files = _files.Where(file => _filter == SearchFilter.All ||
            (_filter == SearchFilter.Folders && file.IsFolder) || (_filter == SearchFilter.Files && !file.IsFolder))
            .DistinctBy(file => file.Path, DockLayout.Keys)
            .Select(file => LocationEntry(file.Name, file.Path, file.IsFolder ? "Pasta" : "Arquivo"));
        var ranked = apps.Concat(files)
            .Select(entry => (Entry: entry, Rank: SearchActions.MatchRank(entry.Name, query)))
            .Where(result => result.Rank != int.MaxValue || result.Entry.Id.StartsWith("file:", StringComparison.Ordinal))
            .OrderBy(result => result.Rank)
            .Select(result => result.Entry);
        if (_location is { } location && _locationType is { } type &&
            (_filter == SearchFilter.All || (_filter == SearchFilter.Folders && type == "Pasta") ||
                (_filter == SearchFilter.Files && type == "Arquivo")))
        {
            ranked = ranked.Prepend(LocationEntry("Abrir " + query, location, type, direct: true));
        }
        return ranked.ToArray();
    }

    private static LauncherEntry LocationEntry(string name, string path, string section, bool direct = false) =>
        new((direct ? "location:" : "file:") + path, name, section,
            () => { DesktopCommands.Open(path); return Task.CompletedTask; },
            ShellIcon: direct ? null : new Lazy<Task<ImageSource?>>(() => ShellIcons.LoadFileAsync(path)), Executable: path);

    private async Task ReadFileResults(string query, SearchFilter filter, int version)
    {
        await Task.Delay(300);
        if (_closed || version != _searchVersion)
            return;
        var files = await _readFiles(query, filter);
        if (_closed || version != _searchVersion)
            return;
        _files = files;
        _searchingFiles = false;
        ShowResults(query);
    }

    private void OnSearchFilter(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<SearchFilter>(tag, out var filter) && filter != _filter)
        {
            _filter = filter;
            _selectionMoved = false;
            _searchVersion++;
            _files = [];
            _searchingFiles = false;
            if (ExplorerSearch is not null)
                UpdateResults();
        }
    }

    private void OnExplorerSearch(object sender, RoutedEventArgs e)
    {
        if (_searchQuery is { Length: > 0 } query)
            DesktopCommands.Open(SearchActions.WindowsSearchUri(query));
    }

    private LauncherEntry[] MergeRegisteredApps()
    {
        var registered = _installed.ToDictionary(app => app.RegisteredId!, DockLayout.Keys);
        var byExecutable = _installed.Where(app => !string.IsNullOrWhiteSpace(app.Executable))
            .GroupBy(app => app.Executable!, DockLayout.Keys)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First(), DockLayout.Keys);
        var used = new HashSet<string>(DockLayout.Keys);
        var merged = new List<LauncherEntry>();
        foreach (var app in _immediate)
        {
            var match = (app.RegisteredId is { } id ? registered.GetValueOrDefault(id) : null) ??
                (app.Executable is { } file ? byExecutable.GetValueOrDefault(file) : null);
            if (match is null)
                merged.Add(app);
            else if (used.Add(match.Id))
                merged.Add(app with
                {
                    RegisteredId = match.RegisteredId,
                    Name = app.Section == "Fixado" ? app.Name : match.Name,
                    ShellIcon = app.Icon is null ? match.ShellIcon : null,
                    Pin = app.Pin ?? match.Pin,
                });
        }
        merged.AddRange(_installed.Where(app => !used.Contains(app.Id))
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase));
        return merged.ToArray();
    }

    private (int Count, DateTimeOffset LastUsed) Rank(LauncherEntry app)
    {
        var local = _usage.Find(app.Id);
        var shell = app.RegisteredId is { } id && !DockLayout.Keys.Equals(app.Id, "shell:" + id)
            ? _usage.Find("shell:" + id) : null;
        var lastLocal = local?.LastUsed ?? DateTimeOffset.MinValue;
        var lastShell = shell?.LastUsed ?? DateTimeOffset.MinValue;
        return ((local?.Count ?? 0) + (shell?.Count ?? 0), lastLocal > lastShell ? lastLocal : lastShell);
    }

    private async void OnLauncherKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
            case Key.Enter when Query.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin:
                e.Handled = true;
                await OpenSelected();
                break;
            case Key.Up or Key.Down when Query.IsKeyboardFocused && _results.Count > 0:
                e.Handled = true;
                _selectionMoved = true;
                Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, _results.Count - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            case Key.Apps or Key.F10 when Results.IsKeyboardFocusWithin &&
                (e.Key == Key.Apps || Keyboard.Modifiers == ModifierKeys.Shift) &&
                Results.SelectedItem is LauncherEntry { Pin: { } pin } selected:
                e.Handled = true;
                ShowResultMenu(pin, (FrameworkElement?)Results.ItemContainerGenerator.ContainerFromItem(selected) ?? Results);
                break;
        }
    }

    private ListBoxItem? ResultAt(object origin) => origin is DependencyObject element
        ? ItemsControl.ContainerFromElement(Results, element) as ListBoxItem : null;

    private void OnResultPress(object sender, MouseButtonEventArgs e)
    {
        if (ResultAt(e.OriginalSource) is not { Content: LauncherEntry entry } item)
            return;
        _pressedResult = entry;
        _selectionMoved = true;
        _pressPosition = e.GetPosition(Results);
        if (entry.Pin is not null && Mouse.Capture(Results, CaptureMode.SubTree))
        {
            item.IsSelected = true;
            e.Handled = true;
        }
    }

    private void OnResultDrag(object sender, MouseEventArgs e)
    {
        if (_pressedResult is not { Pin: { } pin } entry || e.LeftButton != MouseButtonState.Pressed)
            return;
        var delta = e.GetPosition(Results) - _pressPosition;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _pressedResult = null;
        if (Mouse.Captured == Results)
            Mouse.Capture(null);
        _draggingResult = true;
        try
        {
            if (_dock.DragLauncherApp(Results, pin, entry.Icon, entry.Icon is null ? entry.ShellIcon?.Value : null) && !_closed)
                Close();
        }
        finally
        {
            _draggingResult = false;
            if (!_closed && !IsActive)
                Close();
        }
        e.Handled = true;
    }

    private async void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        var pressed = _pressedResult;
        _pressedResult = null;
        if (Mouse.Captured == Results)
            Mouse.Capture(null);
        if (pressed is not null && ResultAt(e.OriginalSource) is { } item && ReferenceEquals(item.Content, pressed))
        {
            item.IsSelected = true;
            await OpenSelected();
        }
    }

    private async void OnIconLoaded(object sender, RoutedEventArgs e) => await LoadEntryIcon((Image)sender);

    private async void OnIconEntryChanged(object sender, DependencyPropertyChangedEventArgs e) => await LoadEntryIcon((Image)sender);

    private async Task LoadEntryIcon(Image image)
    {
        var entry = image.DataContext as LauncherEntry;
        image.Source = null;
        if (entry?.ShellIcon is not { } icon)
            return;
        try
        {
            var source = await icon.Value;
            if (!_closed && ReferenceEquals(image.DataContext, entry))
                image.Source = source;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or ArgumentException) { }
    }

    private void OnResultMenu(object sender, MouseButtonEventArgs e)
    {
        if (ResultAt(e.OriginalSource) is not { Content: LauncherEntry { Pin: { } pin } } item)
            return;
        e.Handled = true;
        ShowResultMenu(pin, item);
    }

    private void ShowResultMenu(DockPin pin, FrameworkElement anchor)
    {
        var menu = new ContextMenu { Style = (Style)_dock.FindResource("WindowSwitcherMenu"), PlacementTarget = anchor };
        _resultMenu = menu;
        menu.Closed += (_, _) => _resultMenu = null;
        var pinned = _dock.IsLauncherPinned(pin);
        var toggle = new MenuItem { Header = pinned ? "Desafixar do dock" : "Fixar no dock" };
        toggle.Click += (_, _) => _dock.SetLauncherPinned(pin, !pinned);
        menu.Items.Add(toggle);
        menu.IsOpen = true;
    }

    private void OnTaskManager(object sender, RoutedEventArgs e) => DesktopCommands.TaskManager();

    private void OnIrisOptions(object sender, RoutedEventArgs e) => _dock.OpenOptions();

    private void OnPowerAction(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<SystemPowerAction>(tag, out var action))
            return;

        var confirmation = action switch
        {
            SystemPowerAction.Sleep => ("Suspender o Windows agora?", "Suspender"),
            SystemPowerAction.Restart => ("Reiniciar o Windows agora? Salve seu trabalho antes de continuar.", "Reiniciar"),
            SystemPowerAction.ShutDown => ("Desligar o Windows agora? Salve seu trabalho antes de continuar.", "Desligar"),
            _ => (string.Empty, string.Empty),
        };
        if (confirmation.Item1.Length != 0)
        {
            _confirmingPowerAction = true;
            try
            {
                if (MessageBox.Show(this, confirmation.Item1, confirmation.Item2,
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
            }
            finally
            {
                _confirmingPowerAction = false;
            }
        }

        try
        {
            SystemPower.Run(action);
            if (!_closed)
                Close();
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, $"Não foi possível {SystemPower.Label(action)}.\n\n{exception.Message}",
                "Íris Dock", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task OpenSelected()
    {
        if (_opening || Results.SelectedItem is not LauncherEntry entry)
            return;
        _opening = true;
        // Give the launcher target a foreground handoff before the popup closes.
        await entry.Open();
        if (!_closed)
            Close();
    }
}

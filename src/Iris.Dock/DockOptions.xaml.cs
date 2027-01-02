using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Iris.Dock;

internal enum TopBarVisibility { Off, Visible, FullScreen, Waiting }

public partial class DockOptions : Window
{
    private readonly Action<DockPreferences> _apply;
    private readonly DockPreferences _original;
    private readonly bool _originalStartWithWindows;
    private readonly Func<DisplayMonitor, TopBarVisibility> _topBarState;
    private readonly DockLayout _originalLayout;
    private readonly Action<DockLayout> _applyLayout;
    private readonly Dictionary<string, string> _pinNames;
    private readonly Stack<(DockLayout Layout, string SelectedId)> _pinUndo = [];
    private DockLayout _draftLayout;
    private readonly List<MonitorChoice> _monitorChoices = [];
    private string[] _disconnected = [];
    private bool _followsPrimary;
    private bool _loading = true;
    private double? _previewLocation;

    internal DockOptions(DockPreferences preferences, Action<DockPreferences> apply, IReadOnlyList<ImageSource> icons,
        IReadOnlyList<DisplayMonitor> monitors, Func<DisplayMonitor, TopBarVisibility> topBarState,
        DockLayout layout, IReadOnlyList<PinnedApp> pinnedApps, Action<DockLayout> applyLayout)
    {
        _original = preferences with { DesignVersion = 1 };
        _originalStartWithWindows = WindowsStartup.IsEnabled;
        _apply = apply;
        _topBarState = topBarState;
        _originalLayout = _draftLayout = layout;
        _applyLayout = applyLayout;
        _pinNames = pinnedApps.ToDictionary(app => app.Id, app => app.Name, DockLayout.Keys);
        InitializeComponent();
        LoadPinnedItems();
        LoadMonitorChoices(monitors);
        LoadPreviewIcons(icons);
        LoadFields(preferences, _originalStartWithWindows);
        if (icons.Count == 0)
            Loaded += async (_, _) => await LoadFallbackIcons();
    }

    private void LoadFields(DockPreferences preferences, bool startWithWindows)
    {
        _loading = true;
        IconSize.Value = preferences.IconSize;
        Spacing.Value = preferences.Spacing;
        Magnification.Value = preferences.Magnification;
        GlassEnabled.IsChecked = preferences.GlassEnabled;
        GlassOpacity.Value = preferences.GlassOpacity;
        GlassCorners.Value = preferences.GlassCorners;
        AnimateWindows.IsChecked = preferences.AnimateWindows;
        ReplaceTaskbar.IsChecked = preferences.ReplaceTaskbar;
        StartWithWindows.IsChecked = startWithWindows;
        SearchShortcutChoice.SelectedValue = preferences.SearchShortcut.ToString();
        StartupError.Visibility = Visibility.Collapsed;
        _followsPrimary = preferences.TopBarMonitors is null;
        _disconnected = (preferences.TopBarMonitors ?? []).Except(_monitorChoices.Select(choice => choice.Monitor.PreferenceId),
            StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var choice in _monitorChoices)
            choice.Check.IsChecked = preferences.ShowsTopBarOn(choice.Monitor);
        _loading = false;
        UpdateDraft();
    }

    private DockPreferences Draft() => _original with
    {
        IconSize = (int)IconSize.Value,
        Spacing = (int)Spacing.Value,
        Magnification = (int)Magnification.Value,
        GlassEnabled = GlassEnabled.IsChecked == true,
        GlassOpacity = (int)GlassOpacity.Value,
        GlassCorners = (int)GlassCorners.Value,
        AnimateWindows = AnimateWindows.IsChecked == true,
        ReplaceTaskbar = ReplaceTaskbar.IsChecked == true,
        SearchShortcut = Enum.Parse<SearchShortcut>((string)SearchShortcutChoice.SelectedValue),
        TopBarMonitors = TopBarSelection(),
    };

    private string[]? TopBarSelection()
    {
        if (_followsPrimary && _monitorChoices.All(choice => (choice.Check.IsChecked == true) == choice.Monitor.IsPrimary))
            return null;

        var ids = _monitorChoices.Where(choice => choice.Check.IsChecked == true)
            .Select(choice => choice.Monitor.PreferenceId).Concat(_disconnected)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return _original.TopBarMonitors is { } original && ids.Length == original.Length &&
            ids.All(id => original.Contains(id, StringComparer.OrdinalIgnoreCase)) ? original : ids;
    }

    private void LoadMonitorChoices(IReadOnlyList<DisplayMonitor> monitors)
    {
        foreach (var monitor in monitors.OrderByDescending(monitor => monitor.IsPrimary).ThenBy(monitor => monitor.Device))
        {
            var description = $"{monitor.Bounds.Width:0} × {monitor.Bounds.Height:0}";
            if (monitor.IsPrimary)
                description = "Principal · " + description;
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = monitor.Label, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock
            {
                Text = description, Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 3, 0, 0),
            });
            var status = new TextBlock
            {
                Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetAutomationId(status, $"TopBarStatus.{monitor.Device}");
            content.Children.Add(status);
            var check = new CheckBox { Content = content, Style = (Style)FindResource("SettingSwitch"), Margin = new Thickness(0, 2, 0, 2) };
            AutomationProperties.SetName(check, $"Barra superior na {monitor.Label}");
            AutomationProperties.SetAutomationId(check, $"TopBar.{monitor.Device}");
            check.Checked += ToggleChanged;
            check.Unchecked += ToggleChanged;
            _monitorChoices.Add(new MonitorChoice(monitor, check, status));
            MonitorChoices.Children.Add(check);
        }
        if (_monitorChoices.Count == 0)
            MonitorChoices.Children.Add(new TextBlock { Text = "Nenhum monitor detectado." });
    }

    private void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateDraft();

    private void ToggleChanged(object sender, RoutedEventArgs e) => UpdateDraft();

    private void SearchShortcutChanged(object sender, SelectionChangedEventArgs e) => UpdateDraft();

    private void UpdateDraft()
    {
        if (_loading)
            return;

        var draft = Draft();
        var startupChanged = (StartWithWindows.IsChecked == true) != _originalStartWithWindows;
        DirtyState.Visibility = draft == _original && !startupChanged && _draftLayout == _originalLayout
            ? Visibility.Collapsed : Visibility.Visible;
        UpdateDockPreview(draft);
        UpdatePanelPreview(draft);
        UpdateMonitorHints();
    }

    internal void UpdateMonitorHints()
    {
        if (_loading)
            return;

        var visible = 0;
        var fullScreen = false;
        var pending = false;
        foreach (var choice in _monitorChoices)
        {
            var current = _topBarState(choice.Monitor);
            var requested = choice.Check.IsChecked == true;
            var changed = requested != (current != TopBarVisibility.Off);
            visible += current == TopBarVisibility.Visible ? 1 : 0;
            fullScreen |= current == TopBarVisibility.FullScreen;
            pending |= changed;
            choice.Status.Text = changed ? (requested ? "Será ligada ao salvar" : "Será desligada ao salvar") : current switch
            {
                TopBarVisibility.Visible => "Visível agora",
                TopBarVisibility.FullScreen => "Recolhida em tela cheia",
                TopBarVisibility.Waiting => "Aguardando a área reservada pelo Windows",
                _ => "Desligada",
            };
            AutomationProperties.SetHelpText(choice.Check, choice.Status.Text);
        }

        TopBarSummary.Text = pending ? "Salve para aplicar a escolha de telas." : visible switch
        {
            1 => "Visível em 1 tela",
            > 1 => $"Visível em {visible} telas",
            _ when fullScreen => "Recolhida em tela cheia",
            _ => "Nenhuma barra visível",
        };
    }

    private void OpenTopBarSettings(object sender, RoutedEventArgs e)
    {
        TopBarTab.IsSelected = true;
        TopBarTab.Focus();
    }

    private void PreviewPointerMoved(object sender, MouseEventArgs e)
    {
        _previewLocation = e.GetPosition(DockPreviewSurface).X - DockPreviewSurface.ActualWidth / 2;
        UpdateDockPreview(Draft());
    }

    private void PreviewPointerLeft(object sender, MouseEventArgs e)
    {
        _previewLocation = null;
        UpdateDockPreview(Draft());
    }

    private void LoadPreviewIcons(IEnumerable<ImageSource> icons)
    {
        DockPreview.Children.Clear();
        PanelPreviewIcons.Children.Clear();
        foreach (var icon in icons.Take(5))
        {
            DockPreview.Children.Add(new Image { Source = icon, VerticalAlignment = VerticalAlignment.Bottom });
            if (PanelPreviewIcons.Children.Count < 3)
                PanelPreviewIcons.Children.Add(new Image { Source = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0) });
        }
    }

    private async Task LoadFallbackIcons()
    {
        try
        {
            var icons = await Task.WhenAll(PinnedApp.CreateDefaults().Select(app => ShellIcons.LoadAsync(app, null)));
            if (IsLoaded)
            {
                LoadPreviewIcons(icons.OfType<ImageSource>());
                UpdateDraft();
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException) { }
    }

    private void UpdateDockPreview(DockPreferences draft)
    {
        var count = DockPreview.Children.Count;
        var slot = draft.IconSize + draft.Spacing + 10;
        var center = _previewLocation is { } location
            ? (count - 1) / 2.0 + location / slot : count / 2;
        var peak = draft.Magnification / 100.0;
        for (var index = 0; index < DockPreview.Children.Count; index++)
        {
            var icon = (Image)DockPreview.Children[index];
            var distance = (index - center) / 1.05;
            var growth = peak * Math.Exp(-distance * distance);
            icon.Width = icon.Height = draft.IconSize * (1 + growth);
            icon.Margin = new Thickness(5 + draft.Spacing / 2.0, 0, 5 + draft.Spacing / 2.0, 7 * growth);
        }
        AutomationProperties.SetHelpText(DockPreview, $"Ícones de {draft.IconSize} pixels, ampliação de {draft.Magnification}%.");
    }

    private void UpdatePanelPreview(DockPreferences draft)
    {
        PanelPreview.Background = new LinearGradientBrush(
            draft.GlassEnabled ? AppLauncher.GlassColor(75, 135, 157, draft.GlassOpacity) : Color.FromRgb(36, 49, 63),
            draft.GlassEnabled ? AppLauncher.GlassColor(31, 63, 91, draft.GlassOpacity) : Color.FromRgb(20, 29, 40), 120);
        PanelPreview.BorderBrush = new SolidColorBrush(draft.GlassEnabled
            ? Color.FromRgb(151, 196, 216) : Color.FromRgb(71, 102, 120));
        PanelPreview.CornerRadius = new CornerRadius(draft.GlassCorners * .72);
    }

    private void RestoreDefaults(object sender, RoutedEventArgs e) => LoadFields(new DockPreferences(), startWithWindows: false);

    private void LoadPinnedItems(string? selectedId = null, int fallbackIndex = 0)
    {
        var keepFocus = PinnedList.IsKeyboardFocusWithin;
        var items = _draftLayout.OrderedPins()
            .Select(pin => new PinnedItem(pin.Id, _pinNames.GetValueOrDefault(pin.Id) ?? pin.Name ?? pin.Id)).ToArray();
        PinnedList.ItemsSource = items;
        var selected = Array.FindIndex(items, item => DockLayout.Keys.Equals(item.Id, selectedId));
        PinnedList.SelectedIndex = selected >= 0 ? selected : Math.Min(fallbackIndex, items.Length - 1);
        if (PinnedList.SelectedItem is { } item)
            PinnedList.ScrollIntoView(item);
        if (keepFocus)
            PinnedList.Focus();
        NoPins.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePinnedCommands();
    }

    private void PinnedSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePinnedCommands();

    private void UpdatePinnedCommands()
    {
        if (UndoPinChange is null)
            return;
        var index = PinnedList.SelectedIndex;
        MovePinUp.IsEnabled = index > 0;
        MovePinDown.IsEnabled = index >= 0 && index < PinnedList.Items.Count - 1;
        RemovePin.IsEnabled = index >= 0;
        UndoPinChange.IsEnabled = _pinUndo.Count > 0;
    }

    private void MovePinnedItem(object sender, RoutedEventArgs e) =>
        MovePinnedItem(((Button)sender).Tag is "-1" ? -1 : 1);

    private void MovePinnedItem(int offset)
    {
        if (PinnedList.SelectedItem is not PinnedItem selected)
            return;
        var target = PinnedList.SelectedIndex + offset;
        if (target < 0 || target >= PinnedList.Items.Count)
            return;
        var anchor = (PinnedItem)PinnedList.Items[target];
        ChangePinnedLayout(_draftLayout.Move(selected.Id, anchor.Id, offset > 0, []), selected, selected.Id,
            target, $"{selected.Name} foi movido.");
    }

    private void RemovePinnedItem(object sender, RoutedEventArgs e) => RemovePinnedItem();

    private void RemovePinnedItem()
    {
        if (PinnedList.SelectedItem is PinnedItem selected)
            ChangePinnedLayout(_draftLayout.Unpin(selected.Id), selected, null, PinnedList.SelectedIndex,
                $"{selected.Name} será desafixado ao salvar.");
    }

    private void ChangePinnedLayout(DockLayout layout, PinnedItem selected, string? nextId, int nextIndex, string feedback)
    {
        if (layout == _draftLayout)
            return;
        _pinUndo.Push((_draftLayout, selected.Id));
        _draftLayout = layout;
        LoadPinnedItems(nextId, nextIndex);
        PinFeedback.Text = feedback;
        UpdateDraft();
    }

    private void UndoPinnedItem(object sender, RoutedEventArgs e)
    {
        if (!_pinUndo.TryPop(out var previous))
            return;
        _draftLayout = previous.Layout;
        LoadPinnedItems(previous.SelectedId);
        PinFeedback.Text = "Alteração desfeita.";
        UpdateDraft();
    }

    private void PinnedListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            RemovePinnedItem();
        else if (e.Key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.Control)
            MovePinnedItem(e.Key == Key.Up ? -1 : 1);
        else
            return;
        e.Handled = true;
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void Save(object sender, RoutedEventArgs e)
    {
        var startWithWindows = StartWithWindows.IsChecked == true;
        if (startWithWindows != _originalStartWithWindows && !WindowsStartup.TrySetEnabled(startWithWindows))
        {
            BehaviorTab.IsSelected = true;
            StartupError.Visibility = Visibility.Visible;
            return;
        }

        _apply(Draft());
        if (_draftLayout != _originalLayout)
            _applyLayout(_draftLayout);
        Close();
    }

    private sealed record MonitorChoice(DisplayMonitor Monitor, CheckBox Check, TextBlock Status);
    private sealed record PinnedItem(string Id, string Name);
}

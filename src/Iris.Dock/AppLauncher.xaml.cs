using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Iris.Dock;

internal sealed record LauncherEntry(string Name, string Section, Func<Task> Open,
    ImageSource? Icon = null, Lazy<Task<ImageSource?>>? ShellIcon = null);

public partial class AppLauncher : Window
{
    private readonly DockWindow _dock;
    private readonly LauncherEntry[] _immediate;
    private LauncherEntry[] _installed = [];
    private readonly ObservableCollection<LauncherEntry> _results = [];
    private bool _closed;
    private bool _opening;

    internal DockWindow Dock => _dock;

    internal AppLauncher(DockWindow dock, LauncherEntry[] immediate, Task<IReadOnlyList<InstalledApp>> installed)
    {
        _dock = dock;
        _immediate = immediate;
        InitializeComponent();
        Results.ItemsSource = _results;
        UpdateResults();
        SourceInitialized += (_, _) => PositionNearDock();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionNearDock);
        Loaded += async (_, _) =>
        {
            PositionNearDock();
            Query.Focus();
            if (SystemParameters.ClientAreaAnimation)
            {
                var duration = TimeSpan.FromMilliseconds(165);
                Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
                PanelOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, duration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
            }
            var apps = await installed;
            if (_closed)
                return;
            _installed = apps.Select(app => new LauncherEntry(app.Name, "",
                () => _dock.OpenInstalledApp(app),
                ShellIcon: new Lazy<Task<ImageSource?>>(() => ShellIcons.LoadAsync(null, null, app)))).ToArray();
            UpdateResults();
        };
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_closed && !IsActive)
                Close();
        });
        Closed += (_, _) => _closed = true;
        PreviewKeyDown += OnLauncherKey;
    }

    private void PositionNearDock()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0 || _closed)
            return;
        var (anchor, work) = _dock.LauncherPlacement();
        var dpi = VisualTreeHelper.GetDpi(this);
        Width = Math.Clamp((work.Width - 20) / dpi.DpiScaleX, MinWidth, 624);
        Height = Math.Clamp((anchor.Y - work.Top - 24) / dpi.DpiScaleY, MinHeight, 400);
        var left = Math.Clamp(anchor.X - Width * dpi.DpiScaleX / 2, work.Left,
            Math.Max(work.Left, work.Right - Width * dpi.DpiScaleX));
        var top = Math.Max(work.Top, anchor.Y - Height * dpi.DpiScaleY - 9);
        DisplayMonitor.MoveWindow(h, (int)Math.Round(left), (int)Math.Round(top));
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (Results is not null)
            UpdateResults();
    }

    private void UpdateResults()
    {
        var query = Query.Text.Trim();
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var comparer = CultureInfo.CurrentCulture.CompareInfo;
        var matches = _immediate.Concat(_installed.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase))
            .DistinctBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .Where(app => query.Length == 0 ||
                comparer.IndexOf(app.Name, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
        _results.Clear();
        foreach (var app in matches)
            _results.Add(app);
        Empty.Visibility = _results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Results.SelectedIndex = _results.Count > 0 ? 0 : -1;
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
                Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, _results.Count - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
        }
    }

    private async void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(Results, origin) is ListBoxItem item)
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

    private void OnIrisOptions(object sender, RoutedEventArgs e) => _dock.OpenOptions();

    private void OnSystemSetting(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string uri })
            return;
        try
        {
            using var settings = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            _dock.Notify("Não foi possível abrir as configurações do Windows.");
        }
        if (!_closed)
            Close();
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

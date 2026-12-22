using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Iris.Dock;

public partial class DockOptions : Window
{
    private readonly Action<DockPreferences> _apply;
    private readonly List<(string Id, CheckBox Check)> _monitorChoices = [];
    private string[] _disconnected = [];

    internal DockOptions(DockPreferences preferences, Action<DockPreferences> apply, IReadOnlyList<DisplayMonitor> monitors)
    {
        InitializeComponent();
        _apply = apply;
        LoadMonitorChoices(monitors);
        LoadFields(preferences);
    }

    private void LoadFields(DockPreferences preferences)
    {
        IconSize.Value = preferences.IconSize;
        Spacing.Value = preferences.Spacing;
        Magnification.Value = preferences.Magnification;
        GlassEnabled.IsChecked = preferences.GlassEnabled;
        GlassOpacity.Value = preferences.GlassOpacity;
        GlassCorners.Value = preferences.GlassCorners;
        AnimateWindows.IsChecked = preferences.AnimateWindows;
        ReplaceTaskbar.IsChecked = preferences.ReplaceTaskbar;
        _disconnected = preferences.TopBarMonitors.Except(_monitorChoices.Select(choice => choice.Id),
            StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var (id, check) in _monitorChoices)
            check.IsChecked = preferences.TopBarMonitors.Contains(id, StringComparer.OrdinalIgnoreCase);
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
                Text = description, Foreground = new SolidColorBrush(Color.FromRgb(176, 197, 210)), FontSize = 12, Margin = new Thickness(0, 3, 0, 0),
            });
            var check = new CheckBox { Content = content };
            AutomationProperties.SetName(check, $"Barra superior na {monitor.Label}");
            AutomationProperties.SetAutomationId(check, $"TopBar.{monitor.Device}");
            _monitorChoices.Add((monitor.PreferenceId, check));
            MonitorChoices.Children.Add(check);
        }
        if (_monitorChoices.Count == 0)
            MonitorChoices.Children.Add(new TextBlock { Text = "Nenhum monitor detectado." });
    }

    private void RestoreDefaults(object sender, RoutedEventArgs e) => LoadFields(new DockPreferences());

    private void Save(object sender, RoutedEventArgs e)
    {
        _apply(new DockPreferences
        {
            IconSize = (int)IconSize.Value,
            Spacing = (int)Spacing.Value,
            Magnification = (int)Magnification.Value,
            GlassEnabled = GlassEnabled.IsChecked == true,
            GlassOpacity = (int)GlassOpacity.Value,
            GlassCorners = (int)GlassCorners.Value,
            DesignVersion = 1,
            AnimateWindows = AnimateWindows.IsChecked == true,
            ReplaceTaskbar = ReplaceTaskbar.IsChecked == true,
            TopBarMonitors = _monitorChoices.Where(choice => choice.Check.IsChecked == true)
                .Select(choice => choice.Id).Concat(_disconnected).ToArray(),
        });
        Close();
    }
}

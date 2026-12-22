using System.Windows;

namespace Iris.Dock;

public partial class DockOptions : Window
{
    private readonly Action<DockPreferences> _apply;

    internal DockOptions(DockPreferences preferences, Action<DockPreferences> apply)
    {
        InitializeComponent();
        _apply = apply;
        LoadFields(preferences);
    }

    private void LoadFields(DockPreferences preferences)
    {
        IconSize.Value = preferences.IconSize;
        Spacing.Value = preferences.Spacing;
        Magnification.Value = preferences.Magnification;
        AnimateWindows.IsChecked = preferences.AnimateWindows;
        ReplaceTaskbar.IsChecked = preferences.ReplaceTaskbar;
    }

    private void RestoreDefaults(object sender, RoutedEventArgs e) => LoadFields(new DockPreferences());

    private void Save(object sender, RoutedEventArgs e)
    {
        _apply(new DockPreferences
        {
            IconSize = (int)IconSize.Value,
            Spacing = (int)Spacing.Value,
            Magnification = (int)Magnification.Value,
            AnimateWindows = AnimateWindows.IsChecked == true,
            ReplaceTaskbar = ReplaceTaskbar.IsChecked == true,
        });
        Close();
    }
}

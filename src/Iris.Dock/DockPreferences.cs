using System.IO;
using System.Text.Json;

namespace Iris.Dock;

internal sealed record DockPreferences
{
    public int IconSize { get; init; } = 28;
    public int Spacing { get; init; } = 5;
    public const int DefaultMagnification = 55;
    public const int MaxMagnification = 85;
    public int Magnification { get; init; } = DefaultMagnification;
    public bool GlassEnabled { get; init; } = true;
    public int GlassOpacity { get; init; } = 62;
    public int GlassCorners { get; init; } = 20;
    public int DesignVersion { get; init; }
    public bool AnimateWindows { get; init; } = true;
    public bool ReplaceTaskbar { get; init; } = true;
    public SearchShortcut SearchShortcut { get; init; }
    // Null follows the primary display. An empty list is an explicit opt-out.
    public string[]? TopBarMonitors { get; init; }

    internal bool ShowsTopBarOn(DisplayMonitor monitor) => TopBarMonitors is { } selected
        ? selected.Contains(monitor.PreferenceId, StringComparer.OrdinalIgnoreCase)
        : monitor.IsPrimary;

    internal static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisDock");

    private static string PathName => Path.Combine(SettingsDirectory, "preferences.json");

    public static DockPreferences Load()
    {
        try
        {
            if (File.Exists(PathName) && JsonSerializer.Deserialize<DockPreferences>(File.ReadAllText(PathName)) is { } saved)
                return saved with
                {
                    IconSize = Math.Clamp(saved.IconSize, 22, 44),
                    Spacing = Math.Clamp(saved.Spacing, 2, 16),
                    Magnification = saved is { DesignVersion: 0, Magnification: 23 }
                        ? DefaultMagnification : Math.Clamp(saved.Magnification, 0, MaxMagnification),
                    GlassOpacity = Math.Clamp(saved.GlassOpacity, 20, 95),
                    GlassCorners = Math.Clamp(saved.GlassCorners, 10, 32),
                    SearchShortcut = Enum.IsDefined(saved.SearchShortcut) ? saved.SearchShortcut : SearchShortcut.None,
                    TopBarMonitors = saved.TopBarMonitors?.Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    DesignVersion = 1,
                };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new DockPreferences();
    }

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(this));
            File.Move(PathName + ".tmp", PathName, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

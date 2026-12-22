using System.IO;
using System.Text.Json;

namespace Iris.Dock;

internal sealed record DockPreferences
{
    public int IconSize { get; init; } = 28;
    public int Spacing { get; init; } = 5;
    public int Magnification { get; init; } = 23;
    public bool AnimateWindows { get; init; } = true;
    public bool ReplaceTaskbar { get; init; } = true;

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
                    Magnification = Math.Clamp(saved.Magnification, 0, 40),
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

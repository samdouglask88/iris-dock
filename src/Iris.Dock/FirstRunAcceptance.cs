using System.IO;
using System.Text.Json;

namespace Iris.Dock;

internal sealed record FirstRunAcceptance(int Revision, DateTimeOffset AcceptedAtUtc)
{
    // A new revision requires confirmation again, even after upgrading in place.
    internal const int CurrentRevision = 1;
    private static string RecordPath => Path.Combine(DockPreferences.SettingsDirectory, "terms-acceptance.json");

    internal static bool HasCurrent()
    {
        try
        {
            return File.Exists(RecordPath) &&
                JsonSerializer.Deserialize<FirstRunAcceptance>(File.ReadAllText(RecordPath)) is
                    { Revision: CurrentRevision, AcceptedAtUtc: var acceptedAt } && acceptedAt != default;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    internal static bool SaveCurrent()
    {
        try
        {
            Directory.CreateDirectory(DockPreferences.SettingsDirectory);
            File.WriteAllText(RecordPath + ".tmp", JsonSerializer.Serialize(
                new FirstRunAcceptance(CurrentRevision, DateTimeOffset.UtcNow)));
            File.Move(RecordPath + ".tmp", RecordPath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

using System.IO;
namespace Iris.Dock;
internal static class RecoveryPolicy
{
    internal static string Marker => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisDock", "closed-by-user");
    internal static bool ShouldRecover(bool running, bool closedByUser) => !running && !closedByUser;
    internal static void SetClosed(bool closed, string? marker = null)
    {
        marker ??= Marker;
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        if (closed) File.WriteAllText(marker, DateTimeOffset.UtcNow.ToString("O"));
        else if (File.Exists(marker)) File.Delete(marker);
    }
}

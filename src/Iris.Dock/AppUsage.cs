using System.IO;
using System.Text.Json;

namespace Iris.Dock;

internal sealed record UsedApp(string Id, int Count, DateTimeOffset LastUsed, DockPin? Link);

internal sealed class AppUsage
{
    private static string PathName => Path.Combine(DockPreferences.SettingsDirectory, "app-usage.json");
    private readonly Dictionary<string, UsedApp> _apps = new(DockLayout.Keys);

    public AppUsage()
    {
        try
        {
            if (!File.Exists(PathName))
                return;
            foreach (var item in JsonSerializer.Deserialize<UsedApp[]>(File.ReadAllText(PathName)) ?? [])
                if (item is { Count: > 0 } && !string.IsNullOrWhiteSpace(item.Id))
                    _apps[item.Id] = item;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public UsedApp? Find(string id) => _apps.GetValueOrDefault(id);
    public IEnumerable<DockPin> Links => _apps.Values.Select(item => item.Link).OfType<DockPin>();

    public void Record(string id, DockPin? link = null)
    {
        var previous = Find(id);
        _apps[id] = new UsedApp(id, Math.Min(9_999, previous?.Count ?? 0) + 1,
            DateTimeOffset.UtcNow, link ?? previous?.Link);
        var kept = _apps.Values.OrderByDescending(item => item.LastUsed).Take(128).ToArray();
        if (_apps.Count > kept.Length)
        {
            _apps.Clear();
            foreach (var item in kept)
                _apps[item.Id] = item;
        }

        try
        {
            Directory.CreateDirectory(DockPreferences.SettingsDirectory);
            File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(kept));
            File.Move(PathName + ".tmp", PathName, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

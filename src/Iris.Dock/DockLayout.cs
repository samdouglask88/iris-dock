using System.IO;
using System.Text.Json;

namespace Iris.Dock;

internal sealed record DockPin(string Id, string? Name = null, string? Executable = null, string? PackageId = null,
    string? Shortcut = null, string? RegisteredId = null)
{
    public static string IdFor(string appKey) => "app:" + appKey;

    public static DockPin? FromWindow(DesktopWindow window, IReadOnlyList<PinnedApp> defaults)
    {
        if (defaults.FirstOrDefault(app => app.Matches(window)) is { } app)
            return new DockPin(app.Id);

        var package = window.PackageAppId ?? (window.AppId?.Contains('!') == true ? window.AppId : null);
        var executable = IsExecutable(window.Executable) ? window.Executable : null;
        if (package is null && executable is null)
            return null;

        return new DockPin(IdFor(window.AppKey), window.MainProcess, executable, package);
    }

    public PinnedApp? Resolve(IReadOnlyList<PinnedApp> defaults)
    {
        if (defaults.FirstOrDefault(app => DockLayout.Keys.Equals(app.Id, Id)) is { } app)
            return app;
        if (!Id.StartsWith("app:", StringComparison.Ordinal) || Id.Length <= 4 || string.IsNullOrWhiteSpace(Name) ||
            (string.IsNullOrWhiteSpace(PackageId) && string.IsNullOrWhiteSpace(RegisteredId) &&
                !IsExecutable(Executable) && !IsShortcut(Shortcut)))
            return null;

        var key = Id[4..];
        var launch = Shortcut ?? Executable ?? "";
        var matchExecutable = Executable;
        string? backup = null;
        if (Shortcut is { } original && IsShortcut(original))
        {
            backup = DockShortcut.ExistingBackup(original);
            if (backup is null && !File.Exists(original))
            {
                if (File.Exists(Executable))
                    launch = Executable!;
                else if (DockShortcut.FindStartMenuShortcut(Name) is { } installed)
                {
                    launch = installed;
                    matchExecutable = DockShortcut.ReadExecutable(installed, allowArguments: true) ?? Executable;
                }
            }
        }

        return new PinnedApp(Id, Name, launch,
            window => DockLayout.Keys.Equals(window.AppKey, key) ||
                (PackageId is not null && DockLayout.Keys.Equals(window.PackageAppId, PackageId)) ||
                (RegisteredId is not null && DockLayout.Keys.Equals(window.AppId, RegisteredId)) ||
                (matchExecutable is not null && (Shortcut is not null || RegisteredId is not null || DockLayout.Keys.Equals(key, matchExecutable))
                    && DockLayout.Keys.Equals(window.Executable, matchExecutable)),
            ShellAppId: PackageId ?? RegisteredId, PackageAppId: PackageId, RegisteredId: RegisteredId, BackupTarget: backup);
    }

    internal static bool IsDroppable(string path) => IsExecutable(path) || IsShortcut(path);

    internal static bool IsExecutable(string? path) => HasExtension(path, ".exe");
    internal static bool IsShortcut(string? path) => HasExtension(path, ".lnk");

    private static bool HasExtension(string? path, string extension) =>
        path is not null && Path.IsPathFullyQualified(path) &&
        Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);
}

internal sealed record DockLayout(DockPin[] Pins, string[] Order)
{
    internal static StringComparer Keys => StringComparer.OrdinalIgnoreCase;
    internal static string FilePath => Path.Combine(DockPreferences.SettingsDirectory, "dock-layout.json");

    public static DockLayout Load(IReadOnlyList<PinnedApp> defaults)
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<DockLayout>(File.ReadAllText(FilePath)) is
                { Pins: not null, Order: not null } saved)
                return new DockLayout(saved.Pins
                    .Where(pin => pin is { Id: not null } && pin.Resolve(defaults) is not null)
                    .DistinctBy(pin => pin.Id, Keys).ToArray(),
                    saved.Order.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(Keys).ToArray());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { }

        var ids = defaults.Select(app => app.Id).ToArray();
        return new DockLayout(ids.Select(id => new DockPin(id)).ToArray(), ids);
    }

    public DockLayout Unpin(string id) => Pins.Any(item => Keys.Equals(item.Id, id))
        ? this with { Pins = Pins.Where(item => !Keys.Equals(item.Id, id)).ToArray() }
        : this;

    internal IEnumerable<DockPin> OrderedPins()
    {
        var pinsById = Pins.ToDictionary(pin => pin.Id, Keys);
        return ExtendOrder([]).Select(id => pinsById.GetValueOrDefault(id)).OfType<DockPin>();
    }

    public DockLayout Pin(DockPin pin, IEnumerable<string> visible) => Pins.Any(item => Keys.Equals(item.Id, pin.Id))
        ? this : new DockLayout([.. Pins, pin], ExtendOrder(visible.Append(pin.Id)).ToArray());

    public DockLayout Move(string source, string anchor, bool after, IEnumerable<string> visible)
    {
        if (Keys.Equals(source, anchor))
            return this;
        var order = ExtendOrder(visible);
        if (order.RemoveAll(id => Keys.Equals(id, source)) != 1)
            return this;
        var target = order.FindIndex(id => Keys.Equals(id, anchor));
        if (target < 0)
            return this;
        order.Insert(target + (after ? 1 : 0), source);
        return order.SequenceEqual(Order, Keys) ? this : this with { Order = order.ToArray() };
    }

    private List<string> ExtendOrder(IEnumerable<string> visible) =>
        Order.Concat(Pins.Select(pin => pin.Id)).Concat(visible).Distinct(Keys).ToList();

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(DockPreferences.SettingsDirectory);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this));
            File.Move(FilePath + ".tmp", FilePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }
}

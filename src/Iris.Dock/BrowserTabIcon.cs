using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media.Imaging;

namespace Iris.Dock;

internal static class BrowserTabIcon
{
    private static readonly Condition AddressBar = new AndCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
        new OrCondition(
            new PropertyCondition(AutomationElement.ClassNameProperty, "OmniboxViewViews"),
            new PropertyCondition(AutomationElement.NameProperty, "Address and search bar"),
            new PropertyCondition(AutomationElement.NameProperty, "Barra de endereço e pesquisa"),
            new PropertyCondition(AutomationElement.NameProperty, "Address field"),
            new PropertyCondition(AutomationElement.NameProperty, "Barra de endereços"),
            new PropertyCondition(AutomationElement.NameProperty, "Campo de endereço")));
    private static readonly Condition BrowserDocument = new AndCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
        new PropertyCondition(AutomationElement.AutomationIdProperty, "RootWebArea"),
        new PropertyCondition(AutomationElement.IsOffscreenProperty, false));

    internal static string? ProfileRoot(DesktopWindow window)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return window.MainProcess.ToLowerInvariant() switch
        {
            "chrome" => Path.Combine(local, "Google", "Chrome", "User Data"),
            "msedge" => Path.Combine(local, "Microsoft", "Edge", "User Data"),
            "brave" => Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"),
            "vivaldi" => Path.Combine(local, "Vivaldi", "User Data"),
            "opera" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Opera Software", window.Executable?.Contains("Opera GX", StringComparison.OrdinalIgnoreCase) == true
                    ? "Opera GX Stable" : "Opera Stable"),
            _ => null,
        };
    }

    internal static (string? Origin, BitmapSource? Icon) Read(nint handle, string profileRoot,
        string? previousOrigin, BitmapSource? previousIcon)
    {
        try
        {
            var browser = AutomationElement.FromHandle(handle);
            var address = browser.FindFirst(TreeScope.Descendants, AddressBar);
            var addressValue = address is { Current.IsOffscreen: false, Current.HasKeyboardFocus: false }
                ? ReadValue(address) : null;
            // Opera GX can expose an empty address field while the visible document still reports its URL.
            var origin = WebOrigin(addressValue) ?? ReadDocumentOrigin(browser);
            if (origin is null)
                return default;
            if (origin == previousOrigin && previousIcon is not null)
                return (origin, previousIcon);

            // Read the existing local cache. The full address stays out of the database query.
            foreach (var database in Databases(profileRoot))
            {
                var bitmap = ReadBitmap(database, origin);
                if (bitmap is not null)
                    return (origin, bitmap);
            }
            return (origin, null);
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException or
            ExternalException or ArgumentException or IOException or UnauthorizedAccessException or DllNotFoundException or
            EntryPointNotFoundException)
        {
            return default;
        }
    }

    private static string? ReadValue(AutomationElement element) =>
        element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
            ? ((ValuePattern)pattern).Current.Value : null;

    private static string? ReadDocumentOrigin(AutomationElement browser)
    {
        var documents = browser.FindAll(TreeScope.Descendants, BrowserDocument).Cast<AutomationElement>();
        return documents.OrderByDescending(document =>
            {
                var bounds = document.Current.BoundingRectangle;
                return bounds.IsEmpty ? 0 : bounds.Width * bounds.Height;
            })
            .Select(document => WebOrigin(ReadValue(document))).OfType<string>().FirstOrDefault();
    }

    private static string? WebOrigin(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;
        address = address.Trim();
        if (!address.Contains("://", StringComparison.Ordinal))
            address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.UserInfo.Length == 0 && uri.HostNameType != UriHostNameType.Unknown ? uri.GetLeftPart(UriPartial.Authority) : null;
    }

    private static IEnumerable<string> Databases(string root)
    {
        if (!Directory.Exists(root))
            yield break;
        var primary = Path.Combine(root, "Default", "Favicons");
        if (File.Exists(primary))
            yield return primary;
        var legacy = Path.Combine(root, "Favicons");
        if (File.Exists(legacy))
            yield return legacy;
        foreach (var profile in Directory.EnumerateDirectories(root, "Profile *"))
        {
            var database = Path.Combine(profile, "Favicons");
            if (File.Exists(database))
                yield return database;
        }
    }

    private static BitmapSource? ReadBitmap(string path, string origin)
    {
        const int readOnly = 1, busy = 5, locked = 6;
        var result = sqlite3_open_v2(path, out var database, readOnly, 0);
        try
        {
            var bitmap = result == 0 ? QueryBitmap(database, origin, out result) : null;
            if (result is not (busy or locked))
                return bitmap;
        }
        finally { sqlite3_close(database); }

        // Chromium can hold an exclusive SQLite transaction while it is open.
        // Use a transient copy of the cache without changing the browser's file or journal.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length is <= 0 or > 64 * 1024 * 1024)
            return null;
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return ReadSnapshot(bytes, origin);
    }

    private static BitmapSource? ReadSnapshot(byte[] bytes, string origin)
    {
        const int readWriteAndCreate = 6, deserializeReadOnly = 4;
        var buffer = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        var database = nint.Zero;
        try
        {
            if (sqlite3_open_v2(":memory:", out database, readWriteAndCreate, 0) != 0 ||
                sqlite3_deserialize(database, "main", buffer.AddrOfPinnedObject(), bytes.Length, bytes.Length, deserializeReadOnly) != 0)
                return null;
            return QueryBitmap(database, origin, out _);
        }
        finally
        {
            sqlite3_close(database);
            buffer.Free();
        }
    }

    private static BitmapSource? QueryBitmap(nint database, string origin, out int result)
    {
        const int row = 100, maxImageBytes = 1024 * 1024;
        const string sql = """
            SELECT b.image_data
            FROM icon_mapping AS m
            JOIN favicon_bitmaps AS b ON b.icon_id = m.icon_id
            WHERE m.page_url >= ?1 AND m.page_url < ?2 AND length(b.image_data) BETWEEN 1 AND 1048576
            ORDER BY (m.page_url = ?1) DESC, abs(b.width - 32), b.last_updated DESC
            LIMIT 1
            """;
        result = sqlite3_prepare_v2(database, sql, -1, out var statement, 0);
        try
        {
            // The '/' and '0' bounds match this origin's pages without including other hosts.
            if (result != 0 || sqlite3_bind_text(statement, 1, origin + "/", -1, -1) != 0 ||
                sqlite3_bind_text(statement, 2, origin + "0", -1, -1) != 0 || (result = sqlite3_step(statement)) != row)
                return null;
            var length = sqlite3_column_bytes(statement, 0);
            var blob = sqlite3_column_blob(statement, 0);
            if (blob == 0 || length is <= 0 or > maxImageBytes)
                return null;
            var data = new byte[length];
            Marshal.Copy(blob, data, 0, length);
            using var stream = new MemoryStream(data);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 32;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is NotSupportedException or FileFormatException) { return null; }
        finally { sqlite3_finalize(statement); }
    }

    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint database, int flags, nint vfs);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_deserialize(nint database, [MarshalAs(UnmanagedType.LPUTF8Str)] string schema,
        nint data, long length, long capacity, int flags);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(nint database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint statement, nint tail);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(nint statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int bytes, nint destructor);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(nint statement);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(nint statement, int index);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint sqlite3_column_blob(nint statement, int index);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(nint statement);
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(nint database);
}

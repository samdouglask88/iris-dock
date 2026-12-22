using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Iris.Dock;

internal static class ShellIcons
{
    private const int IconSize = 48;
    private const int ShellIcon = 0x100;
    private const int StockFolder = 3;
    private const uint GetIcon = 0x007F;
    private const uint AbortIfHung = 2;

    public static Task<ImageSource?> LoadFileAsync(string path) => LoadAsync(() => FromFile(path));

    public static Task<ImageSource?> LoadAsync(PinnedApp? app, DesktopWindow? window, InstalledApp? registered = null) => LoadAsync(() =>
    {
        if (app?.Id == "Explorer" && FromStock(StockFolder) is { } folderIcon)
            return folderIcon;
        var appId = registered?.Id ?? app?.ShellAppId ?? window?.AppId;
        if (appId is not null && FromShellApp(appId) is { } packageIcon)
            return packageIcon;
        if (window is not null && FromWindow(window.Handle) is { } windowIcon)
            return windowIcon;
        return FromFile(window?.Executable) ?? FromFile(app?.AvailableTarget) ??
            FromFile(registered?.Executable ?? registered?.Id) ?? DefaultIcon();
    });

    private static Task<ImageSource?> LoadAsync(Func<ImageSource?> read) => Task.Run(() =>
    {
        var initialized = CoInitializeEx(0, 0) >= 0;
        try { return read(); }
        finally
        {
            if (initialized)
                CoUninitialize();
        }
    });

    private static ImageSource? FromShellApp(string appId)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(@"shell:AppsFolder\" + appId, 0, ref iid, out var factory) < 0 || factory is null)
            return null;

        try
        {
            if (factory.GetImage(new NativeSize(IconSize, IconSize), 0x04 | 0x01, out var bitmap) < 0 || bitmap == 0)
                return null;

            try
            {
                var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    private static ImageSource? FromWindow(nint window)
    {
        if (SendMessageTimeout(window, GetIcon, 1, 0, AbortIfHung, 60, out var icon) == 0 || icon == 0)
            icon = GetClassLongPtr(window, -14);
        if (icon == 0)
            return null;

        var copy = CopyIcon(icon);
        try { return ReadIcon(copy); }
        finally { if (copy != 0) DestroyIcon(copy); }
    }

    private static ImageSource? FromFile(string? path)
    {
        if (path is null || !File.Exists(path) ||
            SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), ShellIcon) == 0)
            return null;

        try { return ReadIcon(info.Icon); }
        finally { if (info.Icon != 0) DestroyIcon(info.Icon); }
    }

    private static ImageSource? FromStock(int id)
    {
        var info = new ShellStockIconInfo { Size = (uint)Marshal.SizeOf<ShellStockIconInfo>() };
        if (SHGetStockIconInfo(id, ShellIcon, ref info) < 0)
            return null;
        try { return ReadIcon(info.Icon); }
        finally { if (info.Icon != 0) DestroyIcon(info.Icon); }
    }

    public static ImageSource? DefaultIcon() => ReadIcon(LoadIcon(0, 32512));

    private static ImageSource? ReadIcon(nint icon)
    {
        if (icon == 0)
            return null;
        var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        image.Freeze();
        return image;
    }

    public static string? ReadAppId(nint window)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref iid, out var store) < 0 || store is null)
            return null;

        var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
        var value = default(PropVariant);
        try
        {
            return store.GetValue(ref key, out value) >= 0 && value.Type == 31
                ? Marshal.PtrToStringUni(value.Pointer) : null;
        }
        finally
        {
            PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeSize(int Width, int Height);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellStockIconInfo
    {
        public uint Size;
        public nint Icon;
        public int SystemImageIndex;
        public int IconIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, uint flags, out nint bitmap);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out IShellItemImageFactory? factory);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(nint window, ref Guid iid, out IPropertyStore? store);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);

    [DllImport("shell32.dll")]
    private static extern int SHGetStockIconInfo(int id, uint flags, ref ShellStockIconInfo info);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint mode);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam,
        uint flags, uint timeout, out nint result);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern nint GetClassLongPtr(nint window, int index);

    [DllImport("user32.dll")]
    private static extern nint CopyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll", EntryPoint = "LoadIconW")]
    private static extern nint LoadIcon(nint instance, nint resource);
}

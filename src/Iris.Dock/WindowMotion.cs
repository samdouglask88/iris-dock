using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace Iris.Dock;

internal sealed class WindowMotion : IDisposable
{
    private const int OverlayStyle = unchecked((int)0x80000004); // WS_POPUP | SS_BLACKRECT
    private const int OverlayExStyle = 0x08000000 | 0x80 | 0x20 | 0x08;
    private const int ShowWithoutActivation = 4;
    private const uint PreserveZOrderWithoutActivation = 0x0014;
    private const uint DestinationRectangle = 0x01;
    private const uint Visible = 0x08;
    private Preview? _preview;

    internal bool IsRestoring(nint window) => _preview is { Handoff: not null } preview && preview.Window == window;

    public Task<bool>? TryPlay(nint window, Rect windowBounds, Rect iconBounds, bool minimize, Action? handoff = null)
    {
        Cancel();
        if (windowBounds.IsEmpty || iconBounds.IsEmpty ||
            !SystemParameters.ClientAreaAnimation || IsCaptureRestricted(window))
            return null;

        var targetSize = Math.Min(iconBounds.Width / windowBounds.Width, iconBounds.Height / windowBounds.Height);
        var width = windowBounds.Width * targetSize;
        var height = windowBounds.Height * targetSize;
        var compact = new Rect(iconBounds.X + (iconBounds.Width - width) / 2,
            iconBounds.Y + (iconBounds.Height - height) / 2, width, height);
        var from = minimize ? windowBounds : compact;
        var to = minimize ? compact : windowBounds;
        // DWM draws directly into this window. Resizing it avoids a WPF layout
        // and render-target resize during every frame of the transition.
        var host = CreateWindowEx(OverlayExStyle, "Static", "Íris · transição", OverlayStyle,
            (int)from.X, (int)from.Y, Math.Max((int)from.Width, 1), Math.Max((int)from.Height, 1),
            0, 0, 0, 0);
        if (host == 0)
            return null;

        if (DwmRegisterThumbnail(host, window, out var thumbnail) != 0)
        {
            DestroyWindow(host);
            return null;
        }
        if (DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0 || size.Width < 1 || size.Height < 1)
        {
            DwmUnregisterThumbnail(thumbnail);
            DestroyWindow(host);
            return null;
        }

        var preview = new Preview(host, window, thumbnail, from, to, minimize ? .22 : .25, handoff);
        if (!Draw(preview, from))
        {
            DwmUnregisterThumbnail(thumbnail);
            DestroyWindow(host);
            return null;
        }

        _preview = preview;
        ShowWindow(host, ShowWithoutActivation);
        CompositionTarget.Rendering += OnRendering;
        return preview.Completion.Task;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_preview is not { } preview || e is not RenderingEventArgs frameTime || preview.LastFrame == frameTime.RenderingTime)
            return;

        preview.LastFrame = frameTime.RenderingTime;
        var elapsed = Stopwatch.GetElapsedTime(preview.Started).TotalSeconds;
        var progress = Math.Min(1, elapsed / preview.Duration);
        var eased = progress * progress * (3 - 2 * progress);
        var from = preview.From;
        var to = preview.To;
        var frame = new Rect(from.X + (to.X - from.X) * eased, from.Y + (to.Y - from.Y) * eased,
            from.Width + (to.Width - from.Width) * eased, from.Height + (to.Height - from.Height) * eased);
        if (!Draw(preview, frame))
            End(completed: true);
        else if (progress == 1)
            End(completed: true);
    }

    private static bool Draw(Preview preview, Rect rect)
    {
        var width = Math.Max(1, (int)Math.Round(rect.Width));
        var height = Math.Max(1, (int)Math.Round(rect.Height));
        if (!SetWindowPos(preview.Host, 0, (int)Math.Round(rect.X), (int)Math.Round(rect.Y),
                width, height, PreserveZOrderWithoutActivation))
            return false;

        var properties = new ThumbnailProperties
        {
            Flags = DestinationRectangle | Visible,
            Destination = new DesktopWindows.NativeRect { Right = width, Bottom = height },
            IsVisible = 1,
        };
        return DwmUpdateThumbnailProperties(preview.Thumbnail, ref properties) == 0;
    }

    private static bool IsCaptureRestricted(nint window) =>
        GetWindowDisplayAffinity(window, out var affinity) && affinity != 0;

    public void Cancel() => End(completed: false);

    private void End(bool completed)
    {
        if (_preview is not { } preview)
            return;
        _preview = null;
        CompositionTarget.Rendering -= OnRendering;
        try
        {
            if (completed)
                preview.Handoff?.Invoke();
        }
        finally
        {
            DwmUnregisterThumbnail(preview.Thumbnail);
            DestroyWindow(preview.Host);
            preview.Completion.SetResult(completed);
        }
    }

    public void Dispose() => Cancel();

    private sealed record Preview(nint Host, nint Window, nint Thumbnail, Rect From, Rect To, double Duration, Action? Handoff)
    {
        public long Started { get; } = Stopwatch.GetTimestamp();
        public TimeSpan? LastFrame { get; set; }
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public DesktopWindows.NativeRect Destination;
        public DesktopWindows.NativeRect Source;
        public byte Opacity;
        public int IsVisible;
        public int ClientOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width, Height; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumb);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(nint thumb, ref ThumbnailProperties properties);

    [DllImport("dwmapi.dll")]
    private static extern int DwmQueryThumbnailSourceSize(nint thumb, out NativeSize size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(nint thumb);

    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(int extendedStyle, string className, string title, int style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);
}

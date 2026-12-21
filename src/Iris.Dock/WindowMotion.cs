using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Iris.Dock;

internal sealed class WindowMotion : IDisposable
{
    private const int OverlayStyle = unchecked((int)0x80000000);
    private const int OverlayExStyle = 0x08000000 | 0x80 | 0x20;
    private const int ShowWithoutActivation = 4;
    private const uint NoActivate = 0x10;
    private const uint DestinationRectangle = 0x01;
    private const uint Visible = 0x08;
    private Preview? _preview;

    public Task<bool>? TryPlay(nint window, Rect windowBounds, Rect iconBounds, bool minimize)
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
        var host = new HwndSource(new HwndSourceParameters("Íris · transição")
        {
            WindowStyle = OverlayStyle,
            ExtendedWindowStyle = OverlayExStyle,
            PositionX = (int)from.X,
            PositionY = (int)from.Y,
            Width = Math.Max((int)from.Width, 1),
            Height = Math.Max((int)from.Height, 1),
        });
        host.RootVisual = new Border { Background = Brushes.Black };

        if (DwmRegisterThumbnail(host.Handle, window, out var thumbnail) != 0)
        {
            host.Dispose();
            return null;
        }
        if (DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0 || size.Width < 1 || size.Height < 1)
        {
            DwmUnregisterThumbnail(thumbnail);
            host.Dispose();
            return null;
        }

        var preview = new Preview(host, thumbnail, from, to, minimize ? .24 : .29);
        if (!Draw(preview, from))
        {
            DwmUnregisterThumbnail(thumbnail);
            host.Dispose();
            return null;
        }

        _preview = preview;
        ShowWindow(host.Handle, ShowWithoutActivation);
        CompositionTarget.Rendering += OnRendering;
        return preview.Completion.Task;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_preview is not { } preview)
            return;

        var elapsed = Stopwatch.GetElapsedTime(preview.Started).TotalSeconds;
        var progress = Math.Min(1, elapsed / preview.Duration);
        var eased = 1 - Math.Pow(1 - progress, 3);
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
        SetWindowPos(preview.Host.Handle, (nint)(-1), (int)Math.Round(rect.X), (int)Math.Round(rect.Y),
            width, height, NoActivate);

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
        DwmUnregisterThumbnail(preview.Thumbnail);
        preview.Host.Dispose();
        preview.Completion.SetResult(completed);
    }

    public void Dispose() => Cancel();

    private sealed record Preview(HwndSource Host, nint Thumbnail, Rect From, Rect To, double Duration)
    {
        public long Started { get; } = Stopwatch.GetTimestamp();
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
}

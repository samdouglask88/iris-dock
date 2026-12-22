using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Iris.Dock;

public partial class AppLauncher
{
    private const int BackdropPadding = 32;
    private bool GlassActive => _design.GlassEnabled && !SystemParameters.HighContrast;

    private void InitializeGlass()
    {
        var corners = _design.GlassCorners;
        Panel.CornerRadius = new CornerRadius(corners);
        PanelInterior.SizeChanged += (_, e) => PanelInterior.Clip = new RectangleGeometry(
            new Rect(e.NewSize), corners - 1, corners - 1);
        GlassTint.Opacity = GlassActive ? _design.GlassOpacity / 100.0 : 1;
        GlassSheen.Visibility = GlassActive ? Visibility.Visible : Visibility.Collapsed;
        if (!GlassActive)
            Panel.BorderBrush = new SolidColorBrush(Color.FromRgb(70, 99, 117));
        Closed += (_, _) => Backdrop.Source = null;
    }

    internal void PrepareGlass()
    {
        if (!GlassActive)
            return;

        // Sample only the panel's backdrop before its HWND is shown. The
        // bitmap stays in memory and is released when the panel closes.
        new WindowInteropHelper(this).EnsureHandle();
        PositionNearDock();
        if (_panelBounds.IsEmpty)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var padX = (int)Math.Ceiling(BackdropPadding * dpi.DpiScaleX);
        var padY = (int)Math.Ceiling(BackdropPadding * dpi.DpiScaleY);
        var width = (int)_panelBounds.Width + 2 * padX;
        var height = (int)_panelBounds.Height + 2 * padY;
        try
        {
            using var bitmap = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen((int)_panelBounds.X - padX, (int)_panelBounds.Y - padY,
                    0, 0, bitmap.Size);
            }
            var handle = bitmap.GetHbitmap();
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(handle, 0, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                Backdrop.Source = source;
            }
            finally { DeleteObject(handle); }
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException)
        {
            // Keep the tinted surface if the desktop cannot be sampled.
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);
}

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Iris.Dock;

public partial class AppLauncher
{
    private const int BackdropPadding = 38;
    private const int BackdropSampleWidth = 152;
    private bool GlassActive => _design.GlassEnabled && !SystemParameters.HighContrast && Section != LauncherSection.Search;

    private void InitializeGlass()
    {
        var corners = _design.GlassCorners;
        Panel.CornerRadius = new CornerRadius(corners);
        PanelInterior.SizeChanged += (_, e) => PanelInterior.Clip = new RectangleGeometry(
            new Rect(e.NewSize), corners - 1, corners - 1);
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
        var region = _panelBounds;
        region.Inflate(padX, padY);
        region.Intersect(_dock.Monitor.Bounds);
        if (region.IsEmpty)
            return;

        try
        {
            using var bitmap = new System.Drawing.Bitmap((int)region.Width, (int)region.Height,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.CopyFromScreen((int)region.Left, (int)region.Top, 0, 0, bitmap.Size);
            Backdrop.Source = ToneBackdrop(bitmap);
            GlassTint.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            // Keep the tinted surface if the desktop cannot be sampled.
        }
    }

    private BitmapSource ToneBackdrop(System.Drawing.Bitmap source)
    {
        var width = Math.Min(source.Width, BackdropSampleWidth);
        var height = Math.Max(1, (int)Math.Round(source.Height * (double)width / source.Width));
        using var sample = new System.Drawing.Bitmap(width, height);
        using (var graphics = System.Drawing.Graphics.FromImage(sample))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(source, 0, 0, width, height);
        }

        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var samplePixel = sample.GetPixel(x, y);
            var tone = GlassColor(samplePixel.R, samplePixel.G, samplePixel.B, _design.GlassOpacity);
            var index = (y * width + x) * 4;
            pixels[index] = tone.B;
            pixels[index + 1] = tone.G;
            pixels[index + 2] = tone.R;
        }

        var backdrop = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        backdrop.Freeze();
        return backdrop;
    }

    internal static Color GlassColor(byte red, byte green, byte blue, int tint)
    {
        // Compress the brightness of the backdrop without washing out its hue.
        var peak = Math.Max(red, Math.Max(green, blue));
        var scale = (112 - 60 * tint / 100.0) / (68 + peak);
        return Color.FromRgb((byte)(17 + red * scale), (byte)(20 + green * scale), (byte)(26 + blue * scale));
    }
}

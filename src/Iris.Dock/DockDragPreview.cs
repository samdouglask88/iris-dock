using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Iris.Dock;

internal sealed class DockDragPreview : IDisposable
{
    private const double WindowSize = 76;
    private Window? _window;
    private object? _owner;
    internal DragPreviewPose? Pose { get; private set; }
    internal DragPreviewPose? PoseFor(object owner) => ReferenceEquals(owner, _owner) ? Pose : null;

    public void Move(object owner, Point pointer, ImageSource? icon, double iconSize)
    {
        if (!SystemParameters.ClientAreaAnimation || icon is null)
            return;
        if (_owner != owner)
            Dispose();
        _owner = owner;

        if (_window is null)
        {
            var scale = new ScaleTransform(DragPreviewPose.Scale, DragPreviewPose.Scale);
            var image = new Image
            {
                Source = icon, Width = iconSize, Height = iconSize,
                RenderTransform = scale, RenderTransformOrigin = new Point(.5, .5),
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var window = new Window
            {
                Title = "Íris · prévia de arraste",
                Width = WindowSize, Height = WindowSize, Background = Brushes.Transparent,
                AllowsTransparency = true, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
                ShowInTaskbar = false, Topmost = true, IsHitTestVisible = false, Focusable = false,
                Content = new Grid { Children = { image } },
            };
            _window = window;
            var handle = new WindowInteropHelper(window).EnsureHandle();
            DesktopWindows.MarkAsToolWindow(handle, mouseTransparent: true);
            Position(pointer, icon);
            window.Show();
            Pose = null;
            var lift = new DoubleAnimation(.95, DragPreviewPose.Scale, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, lift);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, lift);
        }

        Position(pointer, icon);
    }

    private void Position(Point pointer, ImageSource icon)
    {
        if (_window is not { } window)
            return;
        var dpi = VisualTreeHelper.GetDpi(window);
        var center = new Point(pointer.X, pointer.Y - (WindowSize / 2 + 12) * dpi.DpiScaleY);
        if (Pose?.Center != center)
            DisplayMonitor.MoveWindow(new WindowInteropHelper(window).Handle,
                (int)Math.Round(center.X - WindowSize * dpi.DpiScaleX / 2),
                (int)Math.Round(center.Y - WindowSize * dpi.DpiScaleY / 2));
        Pose = new DragPreviewPose(center, icon);
    }

    public void Hide(object owner)
    {
        if (ReferenceEquals(owner, _owner))
            Dispose();
    }

    public void Dispose()
    {
        var window = _window;
        _window = null;
        _owner = null;
        Pose = null;
        window?.Close();
    }
}

internal readonly record struct DragPreviewPose(Point Center, ImageSource Icon)
{
    public const double Scale = 1.6;
}

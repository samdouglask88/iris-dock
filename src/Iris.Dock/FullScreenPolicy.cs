namespace Iris.Dock;
internal static class FullScreenPolicy
{
    internal static bool ShouldSuppress(DesktopSnapshot snapshot,DisplayMonitor monitor)
    {
        if (DesktopWindows.IsFullScreen(snapshot.Foreground,monitor.Bounds)) return true;
        // Capture preserves Z order and excludes the dock's own windows. Use the
        // frontmost application on this monitor when focus is on another monitor
        // or temporarily belongs to a player popup.
        var front = snapshot.Windows.FirstOrDefault(w => !DesktopWindows.IsMinimized(w.Handle) && DisplayMonitor.HandleForWindow(w.Handle)==monitor.Handle);
        return front is not null && DesktopWindows.IsFullScreen(front.Handle,monitor.Bounds);
    }
}

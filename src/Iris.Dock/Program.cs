using System.Windows;

namespace Iris.Dock;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, @"Local\IrisDock.Desktop", out var firstInstance);
        if (!firstInstance)
            return;

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new DockWindow());
    }
}

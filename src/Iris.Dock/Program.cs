using System.Windows;

namespace Iris.Dock;

internal static class Program
{
    internal const string InstanceName = @"Local\IrisDock.Desktop";

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 0)
        {
            TaskbarReplacement.RunWatchdog(args);
            return;
        }

        using var instance = new Mutex(true, InstanceName, out var firstInstance);
        if (!firstInstance)
            return;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var session = new DockSession();
        app.Startup += (_, _) => session.Start();
        app.Run();
    }
}

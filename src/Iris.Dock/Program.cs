using System.Windows;
using System.Diagnostics;
using System.IO;

namespace Iris.Dock;

internal static class Program
{
    internal const string InstanceName = @"Local\IrisDock.Desktop";

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--ensure-running"])
        {
            EnsureRunning();
            return;
        }
        var readyEvent = args is ["--startup-ready", var token] ? StartupReadiness.EventName(token) : null;
        if (args.Length != 0 && readyEvent is null)
        {
            TaskbarReplacement.RunWatchdog(args);
            return;
        }

        using var instance = new Mutex(true, InstanceName, out var firstInstance);
        if (!firstInstance)
            return;

        RecoveryPolicy.SetClosed(false);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        DockSession? session = null;
        app.Startup += (_, _) =>
        {
            if (!FirstRunAcceptance.HasCurrent() && new FirstRunWindow().ShowDialog() != true)
            {
                app.Shutdown();
                return;
            }

            session = new DockSession();
            session.Start(readyEvent is null ? null : () => StartupReadiness.Signal(readyEvent));
        };
        try { app.Run(); }
        finally { session?.Dispose(); }
    }

    private static void EnsureRunning()
    {
        if (!RecoveryPolicy.ShouldRecover(false, File.Exists(RecoveryPolicy.Marker))) return;
        using (var instance = new Mutex(false, InstanceName))
        {
            try
            {
                if (!instance.WaitOne(0))
                    return;
            }
            catch (AbandonedMutexException) { }
            instance.ReleaseMutex();
        }

        if (Environment.ProcessPath is { } executable)
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
    }
}

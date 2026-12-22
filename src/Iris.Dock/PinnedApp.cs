using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Iris.Dock;

internal sealed record PinnedApp(
    string Id, string Name, string LaunchTarget, Func<DesktopWindow, bool> Matches,
    string? ShellAppId = null, string? PackageAppId = null, string? RegisteredId = null, string? BackupTarget = null)
{
    internal string AvailableTarget => BackupTarget is not null && !File.Exists(LaunchTarget) ? BackupTarget : LaunchTarget;

    public void Launch()
    {
        if (RegisteredId is { } registered)
        {
            InstalledApps.Open(new InstalledApp(Name, registered));
            return;
        }
        if (PackageAppId is { } package)
        {
            var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), throwOnError: true)!;
            var activation = (IApplicationActivationManager)Activator.CreateInstance(type)!;
            try { Marshal.ThrowExceptionForHR(activation.ActivateApplication(package, null, 0, out _)); }
            finally { Marshal.ReleaseComObject(activation); }
            return;
        }
        using var process = Process.Start(new ProcessStartInfo(AvailableTarget) { UseShellExecute = true });
    }

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint processId);
    }

    public static IReadOnlyList<PinnedApp> CreateDefaults()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var chrome = FindBrowser("chrome.exe", @"Google\Chrome\Application\chrome.exe");
        var edge = FindBrowser("msedge.exe", @"Microsoft\Edge\Application\msedge.exe");
        var browser = chrome is null
            ? new PinnedApp("Browser", "Microsoft Edge", edge ?? "microsoft-edge:",
                window => window.HasProcess("msedge"))
            : new PinnedApp("Browser", "Google Chrome", chrome,
                window => window.HasProcess("chrome"));

        return
        [
            new("Explorer", "Explorador", Path.Combine(windows, "explorer.exe"),
                window => window.HasProcess("explorer") && window.WindowClass is "CabinetWClass" or "ExploreWClass"),
            browser,
            new("Notepad", "Bloco de Notas", Path.Combine(windows, "System32", "notepad.exe"),
                window => window.HasProcess("notepad"), "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),
            new("Calculator", "Calculadora", Path.Combine(windows, "System32", "calc.exe"),
                window => window.HasProcess("CalculatorApp") || window.HasProcess("Calculator") || window.HasProcess("calc"),
                "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
        ];
    }

    private static string? FindBrowser(string executable, string relativePath)
    {
        var key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + executable;
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var entry = root.OpenSubKey(key);
            if (entry?.GetValue(null) is string path && File.Exists(path))
                return path;
        }

        foreach (var folder in new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData,
        })
        {
            var path = Path.Combine(Environment.GetFolderPath(folder), relativePath);
            if (File.Exists(path))
                return path;
        }

        return null;
    }

}

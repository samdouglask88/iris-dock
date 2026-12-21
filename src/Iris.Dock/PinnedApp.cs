using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Iris.Dock;

internal sealed record PinnedApp(
    string Id, string Name, string LaunchTarget, Func<DesktopWindow, bool> Matches,
    string Highlight, string Shade, string Icon)
{
    public void Launch()
    {
        using var process = Process.Start(new ProcessStartInfo(LaunchTarget) { UseShellExecute = true });
    }

    public static IReadOnlyList<PinnedApp> CreateDefaults()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var chrome = FindBrowser("chrome.exe", @"Google\Chrome\Application\chrome.exe");
        var edge = FindBrowser("msedge.exe", @"Microsoft\Edge\Application\msedge.exe");
        var browser = chrome is null
            ? new PinnedApp("Browser", "Microsoft Edge", edge ?? "microsoft-edge:",
                window => window.HasProcess("msedge"), "#CBF8FF", "#68AECF", Globe)
            : new PinnedApp("Browser", "Google Chrome", chrome,
                window => window.HasProcess("chrome"), "#BDF7E9", "#60C3B2", Globe);

        return
        [
            new("Explorer", "Explorador", Path.Combine(windows, "explorer.exe"),
                window => window.HasProcess("explorer") && window.WindowClass is "CabinetWClass" or "ExploreWClass",
                "#D0F3FF", "#72A6F7", Folder),
            browser,
            new("Notepad", "Bloco de Notas", Path.Combine(windows, "System32", "notepad.exe"),
                window => window.HasProcess("notepad"), "#FFF8CE", "#F0BB6D", Notes),
            new("Calculator", "Calculadora", Path.Combine(windows, "System32", "calc.exe"),
                window => window.HasProcess("CalculatorApp") || window.HasProcess("Calculator") || window.HasProcess("calc"),
                "#F1EAFF", "#A998E7", Calculator),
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

    public const string WindowGrid = "M3,4 H21 V20 H3 Z M3,9 H21 M11,9 V20";
    private const string Folder = "M3,7 H10 L12,9 H21 V19 H3 Z M3,12 H21";
    private const string Globe = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M3,12 H21 M12,3 C7,7 7,17 12,21 C17,17 17,7 12,3";
    private const string Notes = "M6,3 H18 V21 H6 Z M9,8 H15 M9,12 H15 M9,16 H13";
    private const string Calculator = "M5,3 H19 V21 H5 Z M8,6 H16 V9 H8 Z M8,13 H9 M15,13 H16 M8,17 H9 M15,17 H16";
}

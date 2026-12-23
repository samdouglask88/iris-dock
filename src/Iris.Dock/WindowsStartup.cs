using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace Iris.Dock;

internal static class WindowsStartup
{
    internal const string ShortcutName = "Íris Dock.lnk";

    private static string? ShortcutPath
    {
        get
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify);
            return string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, ShortcutName);
        }
    }

    internal static bool IsEnabled => File.Exists(ShortcutPath);

    internal static bool TrySetEnabled(bool enabled)
    {
        if (ShortcutPath is not { } path)
            return false;

        object? shell = null, shortcut = null;
        try
        {
            if (!enabled)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return true;
            }

            if (Environment.ProcessPath is not { } executable)
                return false;
            var launchFile = executable;
            var arguments = "";
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                launchFile = Assembly.GetEntryAssembly()?.Location ?? "";
                if (!File.Exists(launchFile))
                    return false;
                arguments = $"\"{launchFile}\"";
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
            shortcut = ((dynamic)shell).CreateShortcut(path);
            ((dynamic)shortcut).TargetPath = executable;
            ((dynamic)shortcut).Arguments = arguments;
            ((dynamic)shortcut).WorkingDirectory = Path.GetDirectoryName(launchFile)!;
            ((dynamic)shortcut).Description = "Abrir o Íris Dock ao entrar no Windows";
            ((dynamic)shortcut).Save();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException or
            RuntimeBinderException or System.Security.SecurityException)
        {
            return false;
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
                Marshal.ReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.ReleaseComObject(shell);
        }
    }
}

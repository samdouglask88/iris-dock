using System.IO;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace Iris.Dock;

internal static class DockShortcut
{
    public static string? ReadExecutable(string path)
    {
        object? shell = null, shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
            shortcut = ((dynamic)shell).CreateShortcut(path);
            var target = Environment.ExpandEnvironmentVariables((string)((dynamic)shortcut).TargetPath);
            // A shortcut with its own arguments can represent a separate app or profile.
            return DockPin.IsExecutable(target) && string.IsNullOrWhiteSpace((string)((dynamic)shortcut).Arguments)
                ? Path.GetFullPath(target) : null;
        }
        catch (Exception exception) when (exception is COMException or RuntimeBinderException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
                Marshal.ReleaseComObject(shortcut);
            if (shell is not null)
                Marshal.ReleaseComObject(shell);
        }
    }
}

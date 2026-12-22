using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CSharp.RuntimeBinder;

namespace Iris.Dock;

internal static class DockShortcut
{
    private static readonly Lazy<Dictionary<string, string>> StartMenu = new(ReadStartMenu);

    public static string? ReadExecutable(string path, bool allowArguments = false)
    {
        object? shell = null, shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
            shortcut = ((dynamic)shell).CreateShortcut(path);
            var target = Environment.ExpandEnvironmentVariables((string)((dynamic)shortcut).TargetPath);
            // A shortcut with its own arguments can represent a separate app or profile.
            return DockPin.IsExecutable(target) && (allowArguments || string.IsNullOrWhiteSpace((string)((dynamic)shortcut).Arguments))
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

    internal static string? FindStartMenuShortcut(string name) =>
        StartMenu.Value.GetValueOrDefault(name) is { } path && File.Exists(path) ? path : null;

    private static Dictionary<string, string> ReadStartMenu()
    {
        var paths = new Dictionary<string, string>(DockLayout.Keys);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root))
                continue;
            try
            {
                // Prefer the user's menu and the shortcut closest to its root.
                foreach (var path in Directory.EnumerateFiles(root, "*.lnk", options).OrderBy(path => path.Length)
                    .ThenBy(path => path, DockLayout.Keys))
                    paths.TryAdd(Path.GetFileNameWithoutExtension(path), path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return paths;
    }

    internal static string? ExistingBackup(string path)
    {
        var backup = BackupPath(path);
        return File.Exists(backup) ? backup : null;
    }

    internal static void Preserve(string path)
    {
        var backup = BackupPath(path);
        if (!File.Exists(path) || File.Exists(backup))
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Copy(path, backup + ".tmp", overwrite: true);
            File.Move(backup + ".tmp", backup, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private static string BackupPath(string path)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        return Path.Combine(DockPreferences.SettingsDirectory, "shortcuts", key + ".lnk");
    }
}

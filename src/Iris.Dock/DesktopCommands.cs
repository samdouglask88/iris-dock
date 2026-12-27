using System.Diagnostics;
using System.IO;
using System.Windows;
namespace Iris.Dock;
internal static class DesktopCommands
{
    internal static void Properties(string file)
    {
        try { using var process = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, Verb = "properties" }); }
        catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show(ex.Message, "Íris Dock"); }
    }
    internal static void TaskManager() => Open(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"));
    internal static void Open(string target)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show(ex.Message, "Íris Dock"); }
    }
}

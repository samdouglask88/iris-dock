using System.Diagnostics;
using System.IO;
namespace Iris.Dock;
internal static class BrowserActions
{
    internal static string[]? Arguments(string executable,bool privateWindow)
    {
        var name=Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();
        return name switch
        {
            "firefox" => [privateWindow ? "-private-window" : "-new-window","about:blank"],
            "chrome" or "brave" or "vivaldi" => privateWindow ? ["--incognito","--new-window","about:blank"] : ["--new-window","about:blank"],
            "msedge" => privateWindow ? ["--inprivate","--new-window","about:blank"] : ["--new-window","about:blank"],
            "opera" => privateWindow ? ["--private","--new-window","about:blank"] : ["--new-window","about:blank"],
            _ => null,
        };
    }
    internal static void Open(string executable,bool privateWindow)
    {
        var args=Arguments(executable,privateWindow) ?? throw new InvalidOperationException("Navegador não reconhecido.");
        var start=new ProcessStartInfo(executable) {UseShellExecute=false};
        foreach(var argument in args) start.ArgumentList.Add(argument);
        using var process=Process.Start(start);
    }
}

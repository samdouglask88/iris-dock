using System.IO;
using System.Runtime.InteropServices;

namespace Iris.Dock;

internal sealed record InstalledApp(string Name, string Id, string? Executable = null);

internal static class InstalledApps
{
    private const string AppsFolder = "shell:AppsFolder";

    public static Task<IReadOnlyList<InstalledApp>> ReadAsync() => RunInStaAsync(Read);

    internal static Task RunInStaAsync(Action action) => RunInStaAsync(() => { action(); return true; });

    internal static Task<T> RunInStaAsync<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { result.SetResult(action()); }
            catch (Exception exception) { result.SetException(exception); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    private static IReadOnlyList<InstalledApp> Read()
    {
        object? shell = null, folder = null, items = null;
        var apps = new List<InstalledApp>();
        try
        {
            shell = CreateShell();
            folder = ((dynamic)shell).NameSpace(AppsFolder);
            if (folder is not null)
            {
                items = ((dynamic)folder).Items();
                if (items is not null)
                {
                    var count = (int)((dynamic)items).Count;
                    for (var index = 0; index < count; index++)
                    {
                        object? item = ((dynamic)items).Item(index);
                        if (item is null)
                            continue;
                        try
                        {
                            var name = (string?)((dynamic)item).Name;
                            var id = (string?)((dynamic)item).Path;
                            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(id))
                            {
                                string? executable = null;
                                try { executable = ((dynamic)item).ExtendedProperty("System.Link.TargetParsingPath") as string; }
                                catch (COMException) { }
                                apps.Add(new InstalledApp(name, id, executable));
                            }
                        }
                        finally { Release(item); }
                    }
                }
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or
            InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        finally
        {
            Release(items);
            Release(folder);
            Release(shell);
        }
        return apps.DistinctBy(app => app.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static void Open(InstalledApp app)
    {
        object? shell = null, folder = null, item = null;
        try
        {
            shell = CreateShell();
            folder = ((dynamic)shell).NameSpace(AppsFolder);
            if (folder is not null)
                item = ((dynamic)folder).ParseName(app.Id);
            if (item is not null)
                ((dynamic)item).InvokeVerb();
            else if (Path.IsPathFullyQualified(app.Id) && File.Exists(app.Id))
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app.Id) { UseShellExecute = true })) { }
            else
                throw new InvalidOperationException("O app já não consta na lista do Windows.");
        }
        finally
        {
            Release(item);
            Release(folder);
            Release(shell);
        }
    }

    private static object CreateShell() => Activator.CreateInstance(
        Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;

    private static void Release(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
            Marshal.ReleaseComObject(instance);
    }
}

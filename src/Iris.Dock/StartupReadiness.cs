namespace Iris.Dock;

internal static class StartupReadiness
{
    internal static string? EventName(string token) => Guid.TryParseExact(token, "N", out var id)
        ? $@"Local\IrisDock.StartupReady.{id:N}" : null;

    internal static void Signal(string eventName)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(eventName, out var signal))
            {
                using (signal)
                    signal.Set();
            }
        }
        catch (UnauthorizedAccessException) { }
    }
}

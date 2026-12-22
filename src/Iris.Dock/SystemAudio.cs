using System.Runtime.InteropServices;

namespace Iris.Dock;

internal sealed record AudioOutput(string Id, string Name, bool IsDefault);

internal static partial class SystemAudio
{
    private static readonly object OutputLock = new();

    public static int? ReadVolume()
    {
        try { return WithEndpoint(endpoint =>
        {
            endpoint.GetMasterVolumeLevelScalar(out var level);
            return (int)Math.Round(level * 100);
        }); }
        catch (COMException) { return null; }
    }

    public static bool SetVolume(int percent)
    {
        lock (OutputLock)
            try { return WithEndpoint(endpoint =>
            {
                endpoint.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, 0);
                return true;
            }); }
            catch (COMException) { return false; }
    }

    private static IMMDeviceEnumerator CreateEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), throwOnError: true)!)!;

    private static T WithEndpoint<T>(Func<IAudioEndpointVolume, T> action)
    {
        var enumerator = CreateEnumerator();
        IMMDevice? device = null;
        object? endpoint = null;
        try
        {
            // eRender and eMultimedia follow the default playback device.
            enumerator.GetDefaultAudioEndpoint(0, 1, out device);
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, 1, 0, out endpoint);
            return action((IAudioEndpointVolume)endpoint);
        }
        finally
        {
            if (endpoint is not null)
                Marshal.ReleaseComObject(endpoint);
            if (device is not null)
                Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, uint context, nint activationParameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(uint access, out IPropertyStore properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint callback);
        void UnregisterControlChangeNotify(nint callback);
        void GetChannelCount(out uint channels);
        void SetMasterVolumeLevel(float decibels, nint eventContext);
        void SetMasterVolumeLevelScalar(float level, nint eventContext);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float level);
    }
}

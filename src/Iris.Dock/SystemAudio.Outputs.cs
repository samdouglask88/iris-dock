using System.Runtime.InteropServices;

namespace Iris.Dock;

internal static partial class SystemAudio
{
    public static AudioOutput[] Outputs()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = CreateEnumerator();
            var current = DefaultId(enumerator, 1);
            enumerator.EnumAudioEndpoints(0, 1, out collection);
            collection.GetCount(out var count);
            var outputs = new List<AudioOutput>();
            for (uint index = 0; index < count; index++)
            {
                collection.Item(index, out var device);
                try
                {
                    device.GetId(out var id);
                    outputs.Add(new AudioOutput(id, FriendlyName(device), id == current));
                }
                catch (COMException) { }
                finally { Marshal.ReleaseComObject(device); }
            }
            return outputs.OrderByDescending(output => output.IsDefault)
                .ThenBy(output => output.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        catch (COMException) { return []; }
        finally
        {
            if (collection is not null)
                Marshal.ReleaseComObject(collection);
            if (enumerator is not null)
                Marshal.ReleaseComObject(enumerator);
        }
    }

    public static bool SelectOutput(string id)
    {
        lock (OutputLock)
        {
            if (!Outputs().Any(output => output.Id == id))
                return false;

            IMMDeviceEnumerator? enumerator = null;
            IPolicyConfig? policy = null;
            try
            {
                enumerator = CreateEnumerator();
                var previousConsole = DefaultId(enumerator, 0);
                var previousMultimedia = DefaultId(enumerator, 1);
                if (id == previousConsole && id == previousMultimedia)
                    return true;

                // Core Audio exposes enumeration publicly; the desktop policy
                // interface handles the default playback choice.
                var type = Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"), throwOnError: true)!;
                policy = (IPolicyConfig)Activator.CreateInstance(type)!;
                Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, 0));
                try { Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, 1)); }
                catch (COMException)
                {
                    if (previousConsole is not null)
                        policy.SetDefaultEndpoint(previousConsole, 0);
                    return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { return false; }
            finally
            {
                if (policy is not null)
                    Marshal.ReleaseComObject(policy);
                if (enumerator is not null)
                    Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    private static string? DefaultId(IMMDeviceEnumerator enumerator, int role)
    {
        IMMDevice? device = null;
        try
        {
            enumerator.GetDefaultAudioEndpoint(0, role, out device);
            device.GetId(out var id);
            return id;
        }
        catch (COMException) { return null; }
        finally
        {
            if (device is not null)
                Marshal.ReleaseComObject(device);
        }
    }

    private static string FriendlyName(IMMDevice device)
    {
        device.OpenPropertyStore(0, out var store);
        var value = new PropertyValue();
        try
        {
            var key = new PropertyKey(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
            store.GetValue(ref key, out value);
            return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "Saída de áudio" : "Saída de áudio";
        }
        finally
        {
            PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint Property);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropertyValue value);

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropertyValue value);
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}

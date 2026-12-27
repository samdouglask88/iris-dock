using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
namespace Iris.Dock;
internal sealed record AudioApp(string Id, string Name, int Volume, bool Muted, string Device);
internal static class AudioMixer
{
    internal static (int Volume, bool Muted)? Microphone(int? volume = null, bool? muted = null)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            if (volume is { } level) device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(level,0,100)/100f;
            if (muted is { } mute) device.AudioEndpointVolume.Mute = mute;
            return ((int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar*100),device.AudioEndpointVolume.Mute);
        }
        catch (COMException) { return null; }
    }
    internal static AudioApp[] Read()
    {
        var result = new List<AudioApp>();
        Visit((device, session) => {
            if (session.State == AudioSessionState.AudioSessionStateExpired) return;
            var name = session.IsSystemSoundsSession ? "Sons do sistema" : Name(session.GetProcessID);
            result.Add(new AudioApp(device.ID + "|" + session.GetSessionInstanceIdentifier, name,
                (int)Math.Round(session.SimpleAudioVolume.Volume * 100), session.SimpleAudioVolume.Mute, device.FriendlyName));
        });
        return result.OrderBy(a => a.Name).ToArray();
    }
    internal static bool Set(string id, int? volume = null, bool? muted = null)
    {
        var applied = false;
        Visit((device, session) => {
            if (device.ID + "|" + session.GetSessionInstanceIdentifier != id) return;
            if (volume is { } level) session.SimpleAudioVolume.Volume = Math.Clamp(level, 0, 100) / 100f;
            if (muted is { } mute) session.SimpleAudioVolume.Mute = mute;
            applied = true;
        });
        return applied;
    }
    private static string Name(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return string.IsNullOrWhiteSpace(process.MainWindowTitle) ? process.ProcessName : process.MainWindowTitle;
        }
        catch (ArgumentException) { return "Aplicativo encerrado"; }
    }
    private static void Visit(Action<MMDevice, AudioSessionControl> action)
    {
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        using var session = sessions[i];
                        try { action(device, session); }
                        catch (COMException) { }
                    }
                }
                catch (COMException) { }
            }
        }
    }
}

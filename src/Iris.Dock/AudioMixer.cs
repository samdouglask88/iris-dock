using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
namespace Iris.Dock;
internal sealed record AudioApp(string Id, string Name, int Volume, bool Muted, string Device, uint ProcessId = 0, string? Executable = null);
internal sealed record AudioGroup(string Key,string Name,string? Executable,AudioApp[] Sessions);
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
            var pid=session.GetProcessID;
            var executable=Executable(pid);
            var name = session.IsSystemSoundsSession ? "Sons do sistema" : Name(pid,executable);
            result.Add(new AudioApp(device.ID + "|" + session.GetSessionInstanceIdentifier, name,
                (int)Math.Round(session.SimpleAudioVolume.Volume * 100), session.SimpleAudioVolume.Mute, device.FriendlyName,pid,executable));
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
    internal static AudioGroup[] Groups(IEnumerable<AudioApp> sessions) => sessions
        .GroupBy(s=>s.Executable ?? (s.ProcessId == 0 ? "system" : "pid:"+s.ProcessId),StringComparer.OrdinalIgnoreCase)
        .Select(g=>new AudioGroup(g.Key,g.First().Name,g.First().Executable,g.OrderBy(s=>s.Device,StringComparer.CurrentCultureIgnoreCase).ThenBy(s=>s.Id,StringComparer.Ordinal).ToArray()))
        .OrderBy(g=>g.Key=="system").ThenBy(g=>g.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    private static string? Executable(uint pid)
    {
        try {using var process=Process.GetProcessById((int)pid);return process.MainModule?.FileName;}
        catch(Exception ex) when(ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException) {return null;}
    }
    private static string Name(uint pid,string? executable)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var description=executable is null ? null : FileVersionInfo.GetVersionInfo(executable).FileDescription;
            return string.IsNullOrWhiteSpace(description) ? process.ProcessName : description;
        }
        catch (Exception ex) when(ex is ArgumentException or System.IO.IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { return "Aplicativo"; }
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

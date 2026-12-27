using Iris.Dock;
using NAudio.CoreAudioApi;
using Xunit;
public class AudioIsolationTests
{
    [Fact][Trait("Category","Integration")]
    public void AdjustingOneSessionPreservesAnotherAndMaster()
    {
        using var enumerator=new MMDeviceEnumerator();
        using var device=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
        using var first=device.AudioClient; using var second=device.AudioClient;
        first.Initialize(AudioClientShareMode.Shared,AudioClientStreamFlags.NoPersist,1000000,0,first.MixFormat,Guid.NewGuid());
        second.Initialize(AudioClientShareMode.Shared,AudioClientStreamFlags.NoPersist,1000000,0,second.MixFormat,Guid.NewGuid());
        var own=AudioMixer.Read().Where(s=>s.Name.Contains("testhost",StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.True(own.Length>=2,"The isolated audio sessions were not discovered");
        var a=own[^1]; var b=own[^2]; var master=device.AudioEndpointVolume.MasterVolumeLevelScalar;
        try {
            Assert.True(AudioMixer.Set(a.Id,volume:23,muted:true));
            var after=AudioMixer.Read();
            Assert.Equal(23,after.Single(s=>s.Id==a.Id).Volume);
            Assert.True(after.Single(s=>s.Id==a.Id).Muted);
            Assert.Equal(b.Volume,after.Single(s=>s.Id==b.Id).Volume);
            Assert.Equal(b.Muted,after.Single(s=>s.Id==b.Id).Muted);
            Assert.Equal(master,device.AudioEndpointVolume.MasterVolumeLevelScalar);
        } finally {AudioMixer.Set(a.Id,volume:a.Volume,muted:a.Muted);}
    }
}

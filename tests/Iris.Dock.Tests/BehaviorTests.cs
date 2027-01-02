using Iris.Dock;
using Xunit;
using System.Windows;
public class BehaviorTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void PinnedItemsFollowDockOrderAndIncludeUnrankedPins()
    {
        var layout = new DockLayout([new DockPin("A"), new DockPin("B"), new DockPin("C")], ["b", "Running", "A"]);
        Assert.Equal(new[] { "B", "A", "C" }, layout.OrderedPins().Select(pin => pin.Id));
        var moved = layout.Move("C", "A", after: false, visible: []).Unpin("B");
        Assert.Equal(new[] { "C", "A" }, moved.OrderedPins().Select(pin => pin.Id));
        Assert.Contains("Running", moved.Order);
        Assert.Equal(3, layout.Pins.Length);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void StartupSignalsOnlyTheRequestedEvent()
    {
        var token = Guid.NewGuid().ToString("N");
        var name = StartupReadiness.EventName(token)!;
        Assert.Null(StartupReadiness.EventName("old-process"));
        using var expected = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        using var other = new EventWaitHandle(false, EventResetMode.ManualReset, StartupReadiness.EventName(Guid.NewGuid().ToString("N")));
        StartupReadiness.Signal(name);
        Assert.True(expected.WaitOne(0));
        Assert.False(other.WaitOne(0));
    }

    [Fact][Trait("Category","Unit")]
    public void ClosingAndReopeningPersistsIntent()
    {
        var path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"iris-test-"+Guid.NewGuid(),"closed");
        try {
            RecoveryPolicy.SetClosed(true,path); Assert.True(System.IO.File.Exists(path));
            RecoveryPolicy.SetClosed(false,path); Assert.False(System.IO.File.Exists(path));
            RecoveryPolicy.SetClosed(false,path); Assert.False(System.IO.File.Exists(path));
        } finally {System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(path)!);}
    }
    [Theory][InlineData(true,true,false)][InlineData(true,false,false)][InlineData(false,true,false)][InlineData(false,false,true)]
    [Trait("Category","Unit")]
    public void RecoveryRespectsIntent(bool running, bool closed, bool expected) => Assert.Equal(expected, RecoveryPolicy.ShouldRecover(running,closed));
    [Fact][Trait("Category","Unit")]
    public void MonitorPreferencesFollowPrimaryByDefault()
    {
        var monitor = new DisplayMonitor(0,"test",new Rect(0,0,100,100),new Rect(0,0,100,90),true,"screen1");
        Assert.True(new DockPreferences().ShowsTopBarOn(monitor));
        Assert.False((new DockPreferences {TopBarMonitors=[]}).ShowsTopBarOn(monitor));
        Assert.True((new DockPreferences {TopBarMonitors=["SCREEN1"]}).ShowsTopBarOn(monitor));
    }
    [Fact][Trait("Category","Integration")]
    public void AudioSessionsHaveStableKeysAndValidLevels()
    {
        var sessions=AudioMixer.Read();
        Assert.Equal(sessions.Length,sessions.Select(s=>s.Id).Distinct().Count());
        foreach(var session in sessions) { Assert.InRange(session.Volume,0,100); Assert.False(string.IsNullOrWhiteSpace(session.Name)); }
        Assert.False(AudioMixer.Set("nonexistent-session",volume:50));
    }
    [Fact][Trait("Category","Integration")]
    public void MonitorEnumerationReturnsValidBounds()
    {
        var monitors=DisplayMonitor.All(); Assert.NotEmpty(monitors);
        Assert.Single(monitors,m=>m.IsPrimary);
        Assert.All(monitors,m=>Assert.True(m.Bounds.Width>0 && m.Bounds.Height>0));
    }
    [Fact][Trait("Category","Integration")]
    public void InvalidWindowNeverCountsAsFullScreen() => Assert.False(DesktopWindows.IsFullScreen(0,new Rect(0,0,1920,1080)));
}

using Iris.Dock;
using Xunit;
using System.Windows;
using System.Windows.Controls;
using System.Reflection;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
[assembly: CollectionBehavior(DisableTestParallelization = true)]
public class InterfaceTests
{
    private static void Save(Window window,string name)
    {
        Directory.CreateDirectory("TestResults");
        var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine("TestResults",name)); encoder.Save(file);
    }
    [Fact][Trait("Category","EndToEnd")]
    public void LauncherSearchSelectOpenAndAudioLayout()
    {
        Exception? failure=null;
        var thread=new Thread(()=> {
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Startup+=async (_,_)=> {
                DockSession? session=null; DockWindow? dock=null;
                try {
                    session=new DockSession(); dock=new DockWindow(session,DisplayMonitor.All()[0]);
                    dock.Show(); dock.UpdateLayout();
                    dock.SetGameSuppressed(true); Assert.False(dock.IsVisible);
                    dock.SetGameSuppressed(false); Assert.True(dock.IsVisible);
                    var monitor=DisplayMonitor.All()[0];
                    var video=new Window {WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
                        WindowStartupLocation=WindowStartupLocation.Manual,Left=monitor.Bounds.Left,Top=monitor.Bounds.Top,
                        Width=monitor.Bounds.Width,Height=monitor.Bounds.Height,ShowActivated=false};
                    video.Show(); video.UpdateLayout();
                    try {
                        var handle=new WindowInteropHelper(video).Handle;
                        var player=new DesktopWindow(handle,"Test video","Test",new HashSet<string>(),"test",null,null,null);
                        Assert.True(DesktopWindows.IsFullScreen(handle,monitor.Bounds));
                        Assert.True(FullScreenPolicy.ShouldSuppress(new DesktopSnapshot(0,[player]),monitor));
                        var regular=new Window {Width=200,Height=120,Left=monitor.Bounds.Left+40,Top=monitor.Bounds.Top+40,WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false};
                        regular.Show(); regular.UpdateLayout();
                        try {
                            var regularHandle=new WindowInteropHelper(regular).Handle;
                            var front=new DesktopWindow(regularHandle,"Normal","Test",new HashSet<string>(),"test",null,null,null);
                            Assert.False(FullScreenPolicy.ShouldSuppress(new DesktopSnapshot(regularHandle,[front,player]),monitor));
                        } finally {regular.Close();}
                        var otherMonitor=DisplayMonitor.All().FirstOrDefault(m=>m.Handle!=monitor.Handle);
                        if(otherMonitor is not null) Assert.False(FullScreenPolicy.ShouldSuppress(new DesktopSnapshot(handle,[player]),otherMonitor));
                    } finally {video.Close();}
                    var visuals=(System.Collections.IEnumerable)typeof(DockWindow).GetField("_buttons",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(dock)!;
                    var firstVisual=visuals.Cast<object>().First();
                    var browserWindow=new DesktopWindow(new WindowInteropHelper(dock).Handle,"Browser test","Chrome_WidgetWin_1",new HashSet<string>{"chrome"},"chrome",@"C:\Program Files\Google\Chrome\Application\chrome.exe",null,null);
                    typeof(DockWindow).GetMethod("OpenMenu",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(dock,[firstVisual,new DesktopWindow[]{browserWindow},true,null]);
                    var context=(ContextMenu)typeof(DockWindow).GetField("_menu",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(dock)!;
                    Assert.Contains(context.Items.OfType<MenuItem>(),i=>Equals(i.Header,"Nova janela"));
                    Assert.Contains(context.Items.OfType<MenuItem>(),i=>Equals(i.Header,"Nova janela privativa"));
                    Assert.DoesNotContain(context.Items.OfType<MenuItem>(),i=>i.Header is string text && text.StartsWith("Ações —"));
                    context.IsOpen=false;
                    var opened=false;
                    var launcher=new AppLauncher(dock,[new LauncherEntry("test-app","Aplicativo de teste","Teste",()=>{opened=true;return Task.CompletedTask;})],null,new AppUsage(),new DockPreferences{GlassEnabled=false});
                    launcher.Show();
                    var power=(FrameworkElement)launcher.FindName("PowerControls"); Assert.True(power.IsVisible);
                    var query=(TextBox)launcher.FindName("Query"); query.Text="nãoexiste";
                    Assert.Contains(((ListBox)launcher.FindName("Results")).Items.Cast<LauncherEntry>(), e=>e.Id.StartsWith("windows-search:"));
                    query.Text="%appdata%";
                    Assert.Equal("location:"+Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),((LauncherEntry)((ListBox)launcher.FindName("Results")).Items[0]).Id);
                    query.Text="TESTE";
                    var list=(ListBox)launcher.FindName("Results"); Assert.Contains(list.Items.Cast<LauncherEntry>(),e=>e.Id=="test-app");
                    list.SelectedIndex=0;
                    var method=typeof(AppLauncher).GetMethod("OpenSelected",BindingFlags.Instance|BindingFlags.NonPublic)!;
                    await (Task)method.Invoke(launcher,null)!;
                    Assert.True(opened); Assert.False(launcher.IsVisible);
                    // Verify compiled templates and new controls can actually load.
                    var panel=new AppLauncher(dock,[],null,new AppUsage(),new DockPreferences{GlassEnabled=false});
                    panel.Show(); panel.ApplyTemplate(); panel.UpdateLayout();
                    Assert.NotNull(panel.FindName("MixerPanel")); Assert.NotNull(panel.FindName("PowerControls"));
                    var style=(Style)dock.FindResource("WindowSwitcherMenu"); Assert.NotNull(style);
                    await Task.Delay(250); panel.UpdateLayout(); Save(panel,"launcher.png");
                    panel.Close();
                    var bar=new TopBarWindow(session,dock,DisplayMonitor.All()[0]);
                    bar.Show(); bar.UpdateLayout();
                    try {
                        var audio=new AppLauncher(dock,[],null,new AppUsage(),new DockPreferences{GlassEnabled=false},
                            new TopBarAnchor(bar,(FrameworkElement)bar.FindName("VolumeButton"),LauncherSection.Audio));
                        audio.Show(); await Task.Delay(700); audio.UpdateLayout();
                        Assert.True(((FrameworkElement)audio.FindName("MixerSection")).IsVisible);
                        var mixer=(StackPanel)audio.FindName("MixerPanel");
                        Assert.All(mixer.Children.Cast<Expander>(), e=>Assert.False(e.IsExpanded));
                        if(mixer.Children.Count>0) {
                            var first=(Expander)mixer.Children[0]; first.IsExpanded=true;
                            audio.UpdateLayout(); Assert.True(first.IsExpanded);
                            Assert.IsType<StackPanel>(first.Content);
                            first.IsExpanded=false;
                        }
                        await Task.Delay(120); audio.UpdateLayout(); Save(audio,"audio.png");
                        audio.Close();
                    } finally {bar.Close();}
                } catch(Exception ex) {failure=ex;}
                finally {dock?.CloseForSession(); session?.Dispose(); app.Shutdown();}
            };
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(25)),"UI flow did not finish");
        Assert.Null(failure);
    }
}

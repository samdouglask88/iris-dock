using Iris.Dock;
using Xunit;
using System.Windows;
using System.Windows.Controls;
using System.Reflection;
using System.Windows.Threading;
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
                    var opened=false;
                    var launcher=new AppLauncher(dock,[new LauncherEntry("test-app","Aplicativo de teste","Teste",()=>{opened=true;return Task.CompletedTask;})],null,new AppUsage(),new DockPreferences{GlassEnabled=false});
                    launcher.Show();
                    var power=(FrameworkElement)launcher.FindName("PowerControls"); Assert.True(power.IsVisible);
                    var query=(TextBox)launcher.FindName("Query"); query.Text="nãoexiste";
                    Assert.Empty(((ListBox)launcher.FindName("Results")).Items.Cast<object>());
                    query.Text="TESTE";
                    var list=(ListBox)launcher.FindName("Results"); Assert.Single(list.Items.Cast<object>());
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
                        Save(audio,"audio.png");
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

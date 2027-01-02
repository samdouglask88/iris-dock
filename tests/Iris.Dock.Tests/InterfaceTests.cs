using Iris.Dock;
using Xunit;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Reflection;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Runtime.InteropServices;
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
                    var preferences = new DockPreferences { GlassEnabled = false, ReplaceTaskbar = false, TopBarMonitors = [] };
                    var pins = new DockLayout([new DockPin("Explorer"), new DockPin("Notepad"), new DockPin("Calculator")],
                        ["Explorer", "Notepad", "Calculator"]);
                    session = new DockSession(preferences, pins);
                    dock=new DockWindow(session,DisplayMonitor.All()[0]);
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
                    VerifySearchHotKey();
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
                    var delayedResult = new TaskCompletionSource<FileSearchResult[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var startedQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var launcher = new AppLauncher(dock, [
                        new LauncherEntry("test-app", "Aplicativo de teste", "Teste", () => { opened = true; return Task.CompletedTask; }),
                        new LauncherEntry("exact", "Teste", "", () => { opened = true; return Task.CompletedTask; }),
                    ], null, new AppUsage(), preferences, readFiles: (text, _) =>
                    {
                        if (text == "anterior")
                        {
                            startedQuery.SetResult();
                            return delayedResult.Task;
                        }
                        return Task.FromResult(text == "relatório" ? new[] {
                            new FileSearchResult("Relatório.txt", Path.Combine(Path.GetTempPath(), "Relatório.txt"), false),
                            new FileSearchResult("Pasta de relatório", Path.Combine(Path.GetTempPath(), "Relatório"), true),
                        } : []);
                    });
                    launcher.Show();
                    var power=(FrameworkElement)launcher.FindName("PowerControls"); Assert.True(power.IsVisible);
                    var query = (TextBox)launcher.FindName("Query");
                    var list = (ListBox)launcher.FindName("Results");
                    var fallback = (Button)launcher.FindName("ExplorerSearch");
                    var searchStatus = (TextBlock)launcher.FindName("Empty");
                    query.Text = "nãoexiste";
                    Assert.Contains("Consultando", searchStatus.Text);
                    await WaitForUi(() => searchStatus.Text == "Nenhum resultado encontrado.");
                    Assert.Empty(list.Items);
                    Assert.Null(list.SelectedItem);
                    Assert.True(fallback.IsVisible);
                    var method=typeof(AppLauncher).GetMethod("OpenSelected",BindingFlags.Instance|BindingFlags.NonPublic)!;
                    await (Task)method.Invoke(launcher, null)!;
                    Assert.True(launcher.IsVisible);
                    query.Text="%appdata%";
                    Assert.Equal("location:"+Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),((LauncherEntry)list.Items[0]).Id);
                    query.Text = "relatório";
                    await WaitForUi(() => list.Items.Count == 2);
                    var filters = ((WrapPanel)launcher.FindName("SearchFilters")).Children.OfType<RadioButton>().ToArray();
                    filters.Single(button => Equals(button.Tag, "Folders")).IsChecked = true;
                    await WaitForUi(() => list.Items.Count == 1);
                    Assert.Equal("Pasta", Assert.IsType<LauncherEntry>(list.Items[0]).Section);
                    filters.Single(button => Equals(button.Tag, "Files")).IsChecked = true;
                    await WaitForUi(() => list.Items.Count == 1);
                    Assert.Equal("Arquivo", Assert.IsType<LauncherEntry>(list.Items[0]).Section);
                    query.Text = "anterior";
                    await startedQuery.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    filters.Single(button => Equals(button.Tag, "Apps")).IsChecked = true;
                    query.Text="TESTE";
                    delayedResult.SetResult([new FileSearchResult("Anterior.txt", "unused", false)]);
                    await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    Assert.DoesNotContain(list.Items.Cast<LauncherEntry>(), entry => entry.Name == "Anterior.txt");
                    Assert.Contains(list.Items.Cast<LauncherEntry>(), e => e.Id == "test-app");
                    Assert.Equal("exact", Assert.IsType<LauncherEntry>(list.SelectedItem).Id);
                    await (Task)method.Invoke(launcher,null)!;
                    Assert.True(opened); Assert.False(launcher.IsVisible);
                    var compact = new AppLauncher(dock, [], null, new AppUsage(), preferences, section: LauncherSection.Search);
                    compact.Show();
                    Assert.True(((TextBox)compact.FindName("Query")).IsVisible);
                    Assert.False(((WrapPanel)compact.FindName("SearchFilters")).IsVisible);
                    Assert.False(((ListBox)compact.FindName("Results")).IsVisible);
                    compact.Close();

                    VerifyPinnedSettings(preferences, pins, session.PinnedApps);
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

                    var readyName = StartupReadiness.EventName(Guid.NewGuid().ToString("N"))!;
                    using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
                    var startup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    session.Start(() => { StartupReadiness.Signal(readyName); startup.SetResult(); });
                    Assert.False(ready.WaitOne(0));
                    await startup.Task.WaitAsync(TimeSpan.FromSeconds(4));
                    Assert.True(ready.WaitOne(0));
                } catch(Exception ex) {failure=ex;}
                finally {dock?.CloseForSession(); session?.Dispose(); app.Shutdown();}
            };
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(25)),"UI flow did not finish");
        Assert.Null(failure);
    }

    private static async Task WaitForUi(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 40 && !condition(); attempt++)
            await Task.Delay(50);
        Assert.True(condition(), "A interface não chegou ao estado esperado.");
    }

    private static void VerifyPinnedSettings(DockPreferences preferences, DockLayout layout, IReadOnlyList<PinnedApp> pins)
    {
        DockLayout? saved = null;
        DockPreferences? savedPreferences = null;
        DockOptions Open() => new(preferences, draft => savedPreferences = draft, [], [], _ => TopBarVisibility.Off, layout, pins,
            draft => saved = draft);

        var canceled = Open();
        Click(FindButton(canceled, "RemovePin"));
        canceled.Close();
        Assert.Null(saved);

        var options = Open();
        ((TabItem)options.FindName("PinnedTab")).IsSelected = true;
        options.Show();
        options.UpdateLayout();
        var list = (ListBox)options.FindName("PinnedList");
        Assert.True(list.IsVisible);
        Assert.Equal(3, list.Items.Count);
        Click(FindButton(options, "MovePinDown"));
        Assert.Equal(1, list.SelectedIndex);
        Click(FindButton(options, "RemovePin"));
        Assert.Equal(2, list.Items.Count);
        Click(FindButton(options, "UndoPinChange"));
        Assert.Equal(3, list.Items.Count);
        Assert.Equal(1, list.SelectedIndex);
        ((ComboBox)options.FindName("SearchShortcutChoice")).SelectedValue = "CtrlAltSpace";
        Click(FindButton(options, "SaveOptions"));
        Assert.NotNull(saved);
        Assert.Equal(new[] { "Notepad", "Explorer", "Calculator" }, saved.OrderedPins().Select(pin => pin.Id));
        Assert.Equal(SearchShortcut.CtrlAltSpace, savedPreferences!.SearchShortcut);
    }

    private static Button FindButton(Window window, string name) => (Button)window.FindName(name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void VerifySearchHotKey()
    {
        var invoked = false;
        using var hotKey = new SearchHotKey(() => invoked = true);
        var shortcut = hotKey.TrySet(SearchShortcut.CtrlAltSpace) ? SearchShortcut.CtrlAltSpace : SearchShortcut.CtrlShiftSpace;
        Assert.True(hotKey.TrySet(shortcut), "Nenhuma combinação de teste estava disponível.");
        using var competing = new SearchHotKey(() => { });
        Assert.False(competing.TrySet(shortcut));
        var window = (HwndSource)typeof(SearchHotKey).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(hotKey)!;
        SendMessage(window.Handle, 0x0312, (int)shortcut, 0);
        Assert.True(invoked);
        Assert.True(hotKey.TrySet(SearchShortcut.None));
        Assert.True(competing.TrySet(shortcut));
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
}

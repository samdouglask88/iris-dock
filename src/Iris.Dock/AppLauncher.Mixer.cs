using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace Iris.Dock;
public partial class AppLauncher
{
    private readonly HashSet<string> _expandedAudio = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,ImageSource?> _audioIcons = new(StringComparer.OrdinalIgnoreCase);
    private bool _readingMixer;
    private readonly Dictionary<string,int> _pendingVolumes = [];
    private readonly HashSet<string> _writingVolumes = [];
    private async Task RefreshMixer(bool force = false)
    {
        if (_readingMixer || _closed || (!force && (MixerPanel.IsKeyboardFocusWithin || MixerPanel.IsMouseOver))) return;
        _readingMixer = true;
        try
        {
            var mic = await Task.Run(() => AudioMixer.Microphone());
            var apps = await Task.Run(AudioMixer.Read);
            if (_closed) return;
            if (!MicrophoneVolume.IsMouseCaptureWithin && !MicrophoneVolume.IsKeyboardFocusWithin)
            {
                MicrophoneVolume.IsEnabled = mic is not null;
                MicrophoneMute.IsEnabled = mic is not null;
                if (mic is { } input) { MicrophoneVolume.Value = input.Volume; MicrophoneMute.Content = input.Muted ? "Ativar microfone" : "Silenciar microfone"; }
                else MicrophoneMute.Content = "Microfone indisponível";
            }
            MixerPanel.Children.Clear();
            foreach (var group in AudioMixer.Groups(apps))
            {
                var header = new DockPanel { LastChildFill=true, MinWidth=210 };
                var icon = new Image {Width=20,Height=20,Margin=new Thickness(0,0,9,0)};
                if(group.Executable is { } executable)
                {
                    if (!_audioIcons.TryGetValue(executable,out var source))
                    { source = await ShellIcons.LoadFileAsync(executable); _audioIcons[executable]=source; }
                    if (_closed) return;
                    icon.Source=source;
                }
                if(icon.Source is null) header.Children.Add(new TextBlock {Text="\uE8D6",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=18,Margin=new Thickness(0,0,9,0)});
                else header.Children.Add(icon);
                header.Children.Add(new TextBlock {Text=group.Name,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
                var body = new StackPanel {Margin=new Thickness(8,4,8,8)};
                var dropdown = new Expander {Header=header,Content=body,IsExpanded=_expandedAudio.Contains(group.Key),Style=(Style)FindResource("AudioDropdown")};
                dropdown.Expanded += (_,_)=>_expandedAudio.Add(group.Key);
                dropdown.Collapsed += (_,_)=>_expandedAudio.Remove(group.Key);
                foreach(var app in group.Sessions)
                {
                var label = new TextBlock { Text = app.Device, ToolTip = app.Device, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4) };
                var slider = new Slider { Minimum = 0, Maximum = 100, Value = app.Volume, Style = (Style)FindResource("LevelSlider"), IsEnabled = true, Tag = app.Id };
                System.Windows.Automation.AutomationProperties.SetName(slider, "Volume de " + app.Name);
                var reading = new TextBlock { Text = app.Volume + "%", Margin = new Thickness(4,0,4,0) };
                slider.ValueChanged += (_, _) => reading.Text = (int)slider.Value + "%";
                slider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
                    new System.Windows.Controls.Primitives.DragCompletedEventHandler(async (_, _) => await ApplyMixer(slider)));
                slider.PreviewMouseLeftButtonUp += async (_, _) => await ApplyMixer(slider);
                slider.PreviewKeyUp += async (_, e) => { if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown) await ApplyMixer(slider); };
                var mute = new Button { Content = app.Muted ? "Ativar som" : "Silenciar", Style = (Style)FindResource("QuickSetting") };
                mute.Click += async (_, _) => {
                    var next = (string)mute.Content == "Silenciar";
                    if (await Task.Run(() => AudioMixer.Set(app.Id, muted: next))) mute.Content = next ? "Ativar som" : "Silenciar";
                    else MixerFeedback.Text = "A sessão de áudio encerrou ou mudou. Atualize o painel.";
                };
                var row = new StackPanel { Margin = new Thickness(0,4,0,4) };
                var reset = new Button { Content = "Restaurar 100%", Style = (Style)FindResource("QuickSetting") };
                reset.Click += async (_, _) => { if (await Task.Run(() => AudioMixer.Set(app.Id,volume:100,muted:false))) {slider.Value=100;mute.Content="Silenciar";} };
                row.Children.Add(label); row.Children.Add(slider); row.Children.Add(reading); row.Children.Add(mute); row.Children.Add(reset);
                body.Children.Add(row);
                }
                MixerPanel.Children.Add(dropdown);
            }
            MixerFeedback.Text = apps.Length == 0 ? "Nenhum aplicativo com sessão de áudio." : "O volume de cada aplicativo é independente.";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        { if (!_closed) MixerFeedback.Text = "Áudio temporariamente indisponível."; }
        finally { _readingMixer = false; }
    }
    private async Task ApplyMixer(Slider slider)
    {
        var id = (string)slider.Tag;
        _pendingVolumes[id] = (int)slider.Value;
        if (!_writingVolumes.Add(id)) return;
        try
        {
            while (_pendingVolumes.Remove(id, out var volume))
                if (!await Task.Run(() => AudioMixer.Set(id, volume: volume)) && !_closed)
                    MixerFeedback.Text = "Não foi possível alterar esta sessão. Atualize o painel.";
        }
        finally { _writingVolumes.Remove(id); }
    }

    private async void OnMicrophoneVolume(object sender, MouseButtonEventArgs e)
    {
        var volume = (int)MicrophoneVolume.Value;
        if (await Task.Run(() => AudioMixer.Microphone(volume)) is null) MixerFeedback.Text = "Microfone indisponível.";
    }
    private void OnMicrophoneKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            var volume = (int)MicrophoneVolume.Value;
            _ = Task.Run(() => AudioMixer.Microphone(volume));
        }
    }
    private async void OnMicrophoneMute(object sender, RoutedEventArgs e)
    {
        var muted = (string)MicrophoneMute.Content == "Silenciar microfone";
        if (await Task.Run(() => AudioMixer.Microphone(muted: muted)) is not null)
            MicrophoneMute.Content = muted ? "Ativar microfone" : "Silenciar microfone";
    }
    private async void OnRefreshMixer(object sender, RoutedEventArgs e) => await RefreshMixer(force:true);
    private void OnSoundSettings(object sender, RoutedEventArgs e) => DesktopCommands.Open("ms-settings:sound");
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Windows.Devices.Radios;

namespace Iris.Dock;

public partial class AppLauncher
{
    private readonly DispatcherTimer _controlsRefresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _levelsDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private LevelControl[] _levels = [];
    private Radio[] _radios = [];
    private bool _refreshingRadios;
    private bool _changingRadio;
    private bool _switchingOutput;
    private bool _readingOutputs;

    private void InitializeSystemControls()
    {
        var monitor = _dock.Monitor;
        _levels =
        [
            new(VolumeControl, VolumeReading, SystemAudio.ReadVolume, SystemAudio.SetVolume,
                "Nenhuma saída de áudio disponível."),
            new(BrightnessControl, BrightnessReading, () => DisplayBrightness.Read(monitor),
                value => DisplayBrightness.Set(monitor, value), "Este monitor não oferece ajuste de brilho pelo Windows."),
        ];
        _levels = Section switch
        {
            LauncherSection.Network => [],
            LauncherSection.Audio => [_levels[0]],
            _ => _levels,
        };

        _controlsRefresh.Tick += (_, _) => RefreshSystemControls();
        _levelsDebounce.Tick += (_, _) =>
        {
            _levelsDebounce.Stop();
            ApplyPendingLevels();
        };
        Loaded += (_, _) =>
        {
            RefreshSystemControls();
            _controlsRefresh.Start();
            if (Section == LauncherSection.Audio)
                SetOutputChoices(false);
        };
        Closed += (_, _) =>
        {
            _controlsRefresh.Stop();
            _levelsDebounce.Stop();
            ApplyPendingLevels();
        };
    }

    private void RefreshSystemControls()
    {
        foreach (var level in _levels)
        {
            if ((!_switchingOutput || level.Slider != VolumeControl) && !level.Slider.IsMouseCaptureWithin && level.Pending is null)
                _ = UpdateLevel(level);
        }
        if (Section == LauncherSection.Audio) _ = RefreshMixer();
        else _ = RefreshRadios();
        if (OutputChoices.IsVisible && !AudioOutputs.IsMouseOver && !AudioOutputs.IsKeyboardFocusWithin && !_switchingOutput)
            _ = RefreshAudioOutputs();
    }

    private void OnLevelChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_closed || _levels.FirstOrDefault(level => level.Slider == sender) is not { } target ||
            target.Syncing || !target.Slider.IsEnabled)
            return;
        target.Pending = (int)Math.Round(e.NewValue);
        ShowReading(target, target.Pending.Value, applied: true);
        _levelsDebounce.Stop();
        _levelsDebounce.Start();
    }

    private void ApplyPendingLevels()
    {
        foreach (var level in _levels.Where(level => level.Pending is not null))
            _ = UpdateLevel(level);
    }

    private async Task UpdateLevel(LevelControl target)
    {
        if (target.Busy)
            return;
        target.Busy = true;
        try
        {
            // Flush the newest requested value if the panel closes mid-adjustment.
            do
            {
                var wanted = target.Pending;
                target.Pending = null;
                var (current, applied) = await Task.Run(() =>
                {
                    var success = wanted is not { } value || target.Set(value);
                    return (target.Read(), success);
                });

                if (!_closed && (!_switchingOutput || target.Slider != VolumeControl) && target.Pending is null &&
                    (!target.Slider.IsMouseCaptureWithin || !applied))
                {
                    target.Syncing = true;
                    target.Slider.IsEnabled = current is not null;
                    if (current is { } value)
                        target.Slider.Value = value;
                    ShowReading(target, current, applied);
                    target.Syncing = false;
                }
            } while (target.Pending is not null && (_closed || !_levelsDebounce.IsEnabled));
        }
        finally { target.Busy = false; }
    }

    private static void ShowReading(LevelControl target, int? current, bool applied)
    {
        target.Reading.Text = current is not { } value ? "Indisponível" : applied ? $"{value}%" : "Falha ao ajustar";
        var help = current is null ? target.UnavailableMessage : applied ? $"{current}%" : "O Windows não aplicou o ajuste.";
        AutomationProperties.SetHelpText(target.Slider, help);
        target.Reading.ToolTip = help;
    }

    private async Task RefreshRadios()
    {
        if (_changingRadio || _refreshingRadios)
            return;

        _refreshingRadios = true;
        try
        {
            var radios = await Radio.GetRadiosAsync();
            if (!_closed && !_changingRadio)
            {
                _radios = radios.ToArray();
                ShowRadios();
            }
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException)
        {
            if (!_closed && !_changingRadio)
            {
                _radios = [];
                ShowRadios();
            }
        }
        finally { _refreshingRadios = false; }
    }

    private void ShowRadios()
    {
        WifiToggle.Visibility = _radios.Any(radio => radio.Kind == RadioKind.WiFi &&
            radio.State is RadioState.On or RadioState.Off) ? Visibility.Visible : Visibility.Collapsed;
        BluetoothToggle.Visibility = Section != LauncherSection.Network && _radios.Any(radio => radio.Kind == RadioKind.Bluetooth)
            ? Visibility.Visible : Visibility.Collapsed;
        RadioSettings.Visibility = WifiToggle.Visibility == Visibility.Visible || BluetoothToggle.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        ShowRadio(WifiToggle, WifiReading, RadioKind.WiFi);
        ShowRadio(BluetoothToggle, BluetoothReading, RadioKind.Bluetooth);
    }

    private void OnOutputToggle(object sender, RoutedEventArgs e) => SetOutputChoices(OutputToggle.IsChecked == true);

    private void SetOutputChoices(bool expanded)
    {
        OutputToggle.IsChecked = expanded;
        OutputChoices.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (expanded)
            _ = RefreshAudioOutputs();
    }

    private async Task RefreshAudioOutputs(string? feedback = null)
    {
        if (_readingOutputs) return;
        _readingOutputs = true;
        try
        {
            var outputs = await Task.Run(SystemAudio.Outputs);
            if (_closed) return;
            if (AudioOutputs.ItemsSource is not AudioOutput[] previous || !previous.SequenceEqual(outputs))
                AudioOutputs.ItemsSource = outputs;
            AudioOutputs.IsEnabled = !_switchingOutput;
            OutputFeedback.Text = feedback ?? (outputs.Length == 0 ? "Nenhuma saída disponível." : "Saída de áudio");
        }
        finally { _readingOutputs = false; }
    }

    private async void OnSetOutput(object sender, RoutedEventArgs e)
    {
        if (_switchingOutput || sender is not Button { Tag: AudioOutput output })
            return;
        _switchingOutput = true;
        VolumeControl.IsEnabled = false;
        AudioOutputs.IsEnabled = false;
        var volume = _levels.First(level => level.Slider == VolumeControl);
        volume.Pending = null;
        OutputFeedback.Text = "Alterando a saída…";
        var applied = await Task.Run(() => SystemAudio.SelectOutput(output.Id));
        _switchingOutput = false;
        if (_closed)
            return;
        await Task.WhenAll(UpdateLevel(volume), RefreshAudioOutputs(applied ? null : "O Windows não alterou a saída."));
    }

    private void ShowRadio(ToggleButton button, TextBlock reading, RadioKind kind)
    {
        var states = _radios.Where(radio => radio.Kind == kind).Select(radio => radio.State).ToArray();
        var changesAllowed = states.Any(state => state is RadioState.On or RadioState.Off);
        var on = states.Contains(RadioState.On);
        button.IsChecked = on;
        button.IsEnabled = changesAllowed && !_changingRadio;
        reading.Text = states.Length == 0 ? "Sem rádio"
            : !changesAllowed ? "Indisponível"
            : on ? "Ligado" : "Desligado";
        var help = states.Length == 0 ? "O Windows não encontrou um adaptador para este controle." : reading.Text;
        AutomationProperties.SetHelpText(button, help);
        reading.ToolTip = help;
    }

    private async void OnRadioClick(object sender, RoutedEventArgs e)
    {
        if (_changingRadio || _closed)
            return;

        var wifi = sender == WifiToggle;
        var kind = wifi ? RadioKind.WiFi : RadioKind.Bluetooth;
        var name = wifi ? "Wi-Fi" : "Bluetooth";
        var radios = _radios.Where(radio => radio.Kind == kind && radio.State is RadioState.On or RadioState.Off).ToArray();
        var expected = radios.Any(radio => radio.State == RadioState.On) ? RadioState.Off : RadioState.On;
        if (radios.Length == 0)
        {
            ShowRadios();
            return;
        }

        _changingRadio = true;
        RadioFeedback.Visibility = Visibility.Collapsed;
        ShowRadios();
        string? feedback = null;
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed)
                feedback = $"O Windows bloqueou o controle de {name}.";
            else
            {
                if (_closed)
                    return;
                var results = await Task.WhenAll(radios.Select(radio => radio.SetStateAsync(expected).AsTask()));
                if (results.Any(status => status != RadioAccessStatus.Allowed))
                    feedback = $"O Windows bloqueou a alteração de {name}.";
                else
                {
                    for (var attempt = 0; attempt < 12 && radios.Any(radio => radio.State != expected); attempt++)
                        await Task.Delay(100);
                    if (radios.Any(radio => radio.State != expected))
                        feedback = $"{name} ainda não mudou de estado.";
                }
            }
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException)
        {
            feedback = $"Não foi possível alterar {name}.";
        }
        finally
        {
            _changingRadio = false;
            if (!_closed)
            {
                ShowRadios();
                RadioFeedback.Text = feedback;
                RadioFeedback.Visibility = feedback is null ? Visibility.Collapsed : Visibility.Visible;
                if (!IsActive)
                    Close();
            }
        }
    }

    private sealed record LevelControl(Slider Slider, TextBlock Reading, Func<int?> Read,
        Func<int, bool> Set, string UnavailableMessage)
    {
        public int? Pending { get; set; }
        public bool Busy { get; set; }
        public bool Syncing { get; set; }
    }
}

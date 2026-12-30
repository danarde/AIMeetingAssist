using System.Windows;
using System.Windows.Controls;
using MeetingAssist.Core.Audio;

namespace MeetingAssist.App.Main.Pages;

public partial class DevicesPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;
    private DeviceChoices _mic = new([], null);
    private DeviceChoices _loopback = new([], null);

    public DevicesPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
    }

    private IMainHost Host => _shell.Host;

    public void Load() => Load(AudioDevices.Capture(), AudioDevices.Render());

    private void Load(IReadOnlyList<AudioDeviceInfo> mics, IReadOnlyList<AudioDeviceInfo> playback)
    {
        _mic = Fill(MicDevice, new DeviceChoices(mics, Host.Settings.MicDeviceId));
        _loopback = Fill(LoopbackDevice, new DeviceChoices(playback, Host.Settings.LoopbackDeviceId));

        static DeviceChoices Fill(ComboBox box, DeviceChoices choices)
        {
            box.ItemsSource = choices.Labels;
            box.SelectedIndex = choices.Selected;
            return choices;
        }
    }

    public void Save()
    {
        Host.Settings.MicDeviceId = _mic.IdAt(MicDevice.SelectedIndex);
        Host.Settings.LoopbackDeviceId = _loopback.IdAt(LoopbackDevice.SelectedIndex);
    }

    private void OnRefreshDevices(object sender, RoutedEventArgs e)
    {
        var mics = AudioDevices.Capture();
        var playback = AudioDevices.Render();
        Load(mics, playback);
        _shell.Status($"{mics.Count} microphone(s), {playback.Count} playback device(s).");
    }
}

using System.Windows;
using System.Windows.Controls;
using MeetingAssist.Core.Audio;

namespace MeetingAssist.App.Main.Pages;

public partial class DevicesPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;
    private List<AudioDeviceInfo> _micDevices = [];
    private List<AudioDeviceInfo> _loopbackDevices = [];

    public DevicesPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
    }

    private IMainHost Host => _shell.Host;

    public void Load()
    {
        _micDevices = [.. AudioDevices.Capture()];
        _loopbackDevices = [.. AudioDevices.Render()];

        Fill(MicDevice, _micDevices, Host.Settings.MicDeviceId);
        Fill(LoopbackDevice, _loopbackDevices, Host.Settings.LoopbackDeviceId);

        static void Fill(ComboBox box, List<AudioDeviceInfo> devices, string? selectedId)
        {
            var items = new List<string> { "Windows default (recommended)" };
            items.AddRange(devices.Select(d => d.Display));
            box.ItemsSource = items;

            var index = selectedId is null ? -1 : devices.FindIndex(d => d.Id == selectedId);

            // A pinned device that is no longer connected must not silently become a different
            // device: fall back to the default entry and let the user notice.
            box.SelectedIndex = index >= 0 ? index + 1 : 0;
        }
    }

    public void Save()
    {
        Host.Settings.MicDeviceId = SelectedDeviceId(MicDevice, _micDevices);
        Host.Settings.LoopbackDeviceId = SelectedDeviceId(LoopbackDevice, _loopbackDevices);

        // Index 0 is the "Windows default" entry, so the device list is offset by one.
        static string? SelectedDeviceId(ComboBox box, List<AudioDeviceInfo> devices) =>
            box.SelectedIndex > 0 && box.SelectedIndex - 1 < devices.Count
                ? devices[box.SelectedIndex - 1].Id
                : null;
    }

    private void OnRefreshDevices(object sender, RoutedEventArgs e)
    {
        Load();
        _shell.Status($"{_micDevices.Count} microphone(s), {_loopbackDevices.Count} playback device(s).");
    }
}

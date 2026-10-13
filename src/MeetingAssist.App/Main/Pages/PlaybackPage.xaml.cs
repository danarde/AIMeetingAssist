using System.Windows;
using System.Windows.Controls;

namespace MeetingAssist.App.Main.Pages;

public partial class PlaybackPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;

    public PlaybackPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
    }

    private IMainHost Host => _shell.Host;

    public void Load()
    {
        PlaybackMode.IsChecked = Host.Settings.PlaybackMode;
        MicWav.Text = Host.Settings.MicWavPath ?? "";
        LoopbackWav.Text = Host.Settings.LoopbackWavPath ?? "";
        PlaybackRealTime.IsChecked = Host.Settings.PlaybackRealTime;
    }

    public void Save()
    {
        var settings = Host.Settings;
        settings.PlaybackMode = PlaybackMode.IsChecked == true;
        settings.MicWavPath = Trimmed(MicWav.Text);
        settings.LoopbackWavPath = Trimmed(LoopbackWav.Text);
        settings.PlaybackRealTime = PlaybackRealTime.IsChecked == true;

        if (settings.PlaybackMode && !settings.PlaybackReady)
            _shell.Warn("Playback is on, but one of the WAV files is missing. The session will use live audio.");

        static string? Trimmed(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private void OnBrowseMicWav(object sender, RoutedEventArgs e) => Browse(MicWav);

    private void OnBrowseLoopbackWav(object sender, RoutedEventArgs e) => Browse(LoopbackWav);

    private static void Browse(TextBox target)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "WAV audio (*.wav)|*.wav|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true) target.Text = dialog.FileName;
    }
}

using System.Globalization;
using System.Windows.Controls;

namespace MeetingAssist.App.Main.Pages;

public partial class GeneralPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;

    public GeneralPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
    }

    private IMainHost Host => _shell.Host;

    public void Load()
    {
        NarrowSeconds.Text = Host.Settings.NarrowAskSeconds.ToString(CultureInfo.InvariantCulture);
        WideSeconds.Text = Host.Settings.WideAskSeconds.ToString(CultureInfo.InvariantCulture);
        StorageText.Text = Host.StorageDescription;
    }

    public void Save()
    {
        var settings = Host.Settings;
        settings.NarrowAskSeconds = ParseInt(NarrowSeconds.Text, settings.NarrowAskSeconds);
        settings.WideAskSeconds = ParseInt(WideSeconds.Text, settings.WideAskSeconds);
    }

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
}

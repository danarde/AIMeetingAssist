using System.Globalization;
using System.Windows.Controls;
using MeetingAssist.App.Overlay;

namespace MeetingAssist.App.Main.Pages;

public partial class OverlayPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;

    public OverlayPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
    }

    private IMainHost Host => _shell.Host;

    public void Load()
    {
        OverlayPreset.ItemsSource = OverlaySettings.Presets.Select(p => p.Display).ToList();
        OverlayPreset.SelectedIndex =
            Math.Clamp(Host.Overlay.PresetIndex, 0, OverlaySettings.Presets.Length - 1);

        OverlayFontSize.Text = Host.Overlay.FontSize.ToString(CultureInfo.InvariantCulture);
        OverlayWidth.Text = Host.Overlay.Width.ToString(CultureInfo.InvariantCulture);
        OverlayMaxHeight.Text = Host.Overlay.MaxHeight.ToString(CultureInfo.InvariantCulture);
    }

    public void Save()
    {
        var overlay = Host.Overlay;

        overlay.FontSize = ParseDouble(OverlayFontSize.Text, overlay.FontSize, 10, 48);
        overlay.Width = ParseDouble(OverlayWidth.Text, overlay.Width, 240, 1400);
        overlay.MaxHeight = ParseDouble(OverlayMaxHeight.Text, overlay.MaxHeight, 120, 2000);

        if (OverlayPreset.SelectedIndex >= 0 && OverlayPreset.SelectedIndex != overlay.PresetIndex)
            Host.ApplyOverlayPreset(OverlayPreset.SelectedIndex);

        overlay.Save();
    }

    private static double ParseDouble(string text, double fallback, double min, double max) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, min, max)
            : fallback;
}

using System.Windows;
using System.Windows.Controls;

namespace MeetingAssist.App.Main.Pages;

public partial class MeetingTable : UserControl
{
    public MeetingTable()
    {
        InitializeComponent();
    }

    /// <summary>What Export and Delete do. Set by the page the table is on.</summary>
    public MeetingActions? Actions { get; set; }

    public static readonly DependencyProperty CanExportProperty = DependencyProperty.Register(
        nameof(CanExport), typeof(bool), typeof(MeetingTable), new PropertyMetadata(true));

    /// <summary>
    /// False during a meeting, for Export and Delete alike. Export opens the folder in Explorer,
    /// an ordinary window that a screen share would show, and this app puts nothing on screen
    /// that a share can see; the meeting being held is itself one of the rows Delete could hit.
    /// </summary>
    public bool CanExport
    {
        get => (bool)GetValue(CanExportProperty);
        set => SetValue(CanExportProperty, value);
    }

    public void Show(IReadOnlyList<MeetingRow> rows)
    {
        List.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MeetingRow row }) Actions?.Export(row);
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MeetingRow row } && Actions is { } actions)
            await actions.DeleteAsync(row);
    }
}

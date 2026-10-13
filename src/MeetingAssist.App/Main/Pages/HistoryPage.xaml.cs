using System.Windows;
using System.Windows.Controls;

namespace MeetingAssist.App.Main.Pages;

public partial class HistoryPage : UserControl
{
    private readonly IShell _shell;
    private readonly MeetingActions _actions;

    public HistoryPage(IShell shell, MeetingActions actions)
    {
        _shell = shell;
        _actions = actions;
        InitializeComponent();

        All.Actions = actions;
        actions.ProblemChanged += problem => ExportProblem.ShowProblem(problem);
    }

    public bool CanExport
    {
        set => All.CanExport = value;
    }

    public void Show(IReadOnlyList<MeetingRow> meetings)
    {
        All.Show(meetings);
        ExportFolderText.Text = $"Exports are saved to {_shell.Host.TranscriptFolder}.";
    }

    private void OnOpenExportFolder(object sender, RoutedEventArgs e) => _actions.OpenFolder();
}

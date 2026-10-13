using System.Windows;
using System.Windows.Controls;

namespace MeetingAssist.App.Main;

/// <summary>Small things the pages do to their controls in the same way.</summary>
public static class ControlExtensions
{
    /// <summary>The line shows <paramref name="problem"/>, or is collapsed when there is none.</summary>
    public static void ShowProblem(this TextBlock line, string? problem)
    {
        line.Text = problem ?? "";
        line.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Lists <paramref name="choices"/> and selects one. The list is replaced only when it
    /// changed, so a picker refilled from its own SelectionChanged keeps its items.
    /// </summary>
    public static void Show(this ComboBox picker, (IReadOnlyList<string> Names, string Selected) choices)
    {
        if (picker.ItemsSource is not IEnumerable<string> current || !current.SequenceEqual(choices.Names))
            picker.ItemsSource = choices.Names;
        picker.SelectedItem = choices.Selected;
    }
}

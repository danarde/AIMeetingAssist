using System.Windows;
using System.Windows.Controls;
using MeetingAssist.App.Interop;

namespace MeetingAssist.App.Main.Pages;

public partial class HomePage : UserControl
{
    /// <summary>How many meetings Home shows; History has them all.</summary>
    private const int RecentMeetings = 5;

    private readonly IShell _shell;
    private readonly ProfileEditor _profile;

    /// <summary>Set while the picker is filled in code, so that is not taken for a choice.</summary>
    private bool _filling;

    public HomePage(IShell shell, ProfileEditor profile, MeetingActions actions)
    {
        _shell = shell;
        _profile = profile;
        InitializeComponent();

        Recent.Actions = actions;
        actions.ProblemChanged += problem => ExportProblem.ShowProblem(problem);

        profile.Changed += FillPicker;
        FillPicker();
    }

    private IMainHost Host => _shell.Host;

    /// <summary>Warnings, the latest meetings and the storage line, read afresh from the host.</summary>
    public void Show(IReadOnlyList<MeetingRow> meetings)
    {
        var warnings = Host.Warnings();
        WarningList.ItemsSource = warnings;
        WarningsCard.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Recent.Show(meetings.Take(RecentMeetings).ToList());
        SeeAll.Content = $"See all {meetings.Count}";
        SeeAll.Visibility = meetings.Count > RecentMeetings ? Visibility.Visible : Visibility.Collapsed;
        Storage.Text = Host.StorageDescription;
    }

    /// <summary>The start and stop buttons, for whether a meeting or a rehearsal is running.</summary>
    public void ShowSessionState()
    {
        var running = Host.SessionRunning;
        var noun = Host.Rehearsing ? "rehearsal" : "meeting";

        Heading.Text = running ? $"{Capitalised(noun)} in progress" : "Ready for your next meeting";
        Lead.Text = running
            ? "The overlay is showing the cue notes. Stop here, from the overlay, or with the hotkey."
            : "Pick the profile for this meeting and start. The overlay appears and this window hides; it comes back when the meeting ends.";

        StartButton.Style = (Style)FindResource(running ? "Danger" : "Primary");
        StartGlyph.Text = running ? "" : "";
        StartLabel.Text = running ? $"Stop {noun}" : "Start meeting";
        RehearseButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        ProfilePicker.IsEnabled = !running;
        Recent.CanExport = !running;

        var combo = Binding(HotkeyAction.ToggleSession);
        StartHint.Text = combo is null
            ? ""
            : $"{combo} starts and stops a meeting from anywhere, without this window.";
        StartHint.Visibility = combo is null ? Visibility.Collapsed : Visibility.Visible;

        static string Capitalised(string word) => char.ToUpperInvariant(word[0]) + word[1..];
    }

    /// <summary>A line under the start buttons: how the last start or stop went.</summary>
    public void ShowOutcome(string message, bool problem)
    {
        OutcomeText.Text = message;
        OutcomeText.Foreground = Palette.Of(problem ? "Warn" : "Muted");
        OutcomeText.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The bound combination, or null when there is none or another app owns it.</summary>
    private string? Binding(HotkeyAction action) =>
        Host.Hotkeys.Bindings.TryGetValue(action.ToString(), out var combo)
        && combo.Length > 0
        && !Host.FailedHotkeys.Contains(combo, StringComparer.OrdinalIgnoreCase)
            ? combo
            : null;

    private void FillPicker()
    {
        _filling = true;
        ProfilePicker.Show(_profile.Choices());
        _filling = false;
    }

    private void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && ProfilePicker.SelectedItem is string name) _profile.Choose(name);
    }

    private void OnEditProfile(object sender, RoutedEventArgs e) => _shell.Navigate(Section.Profile);

    private void OnFixWarning(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: Section section }) _shell.Navigate(section);
    }

    private void OnSeeAll(object sender, RoutedEventArgs e) => _shell.Navigate(Section.History);

    private void OnStartMeeting(object sender, RoutedEventArgs e) => _ = StartOrStopAsync(rehearse: false);

    private void OnRehearse(object sender, RoutedEventArgs e) => _ = StartOrStopAsync(rehearse: true);

    private async Task StartOrStopAsync(bool rehearse)
    {
        if (Host.SessionRunning)
        {
            StartButton.IsEnabled = false;
            try
            {
                await Host.StopMeetingAsync();
            }
            finally
            {
                StartButton.IsEnabled = true;
            }
            return;
        }

        // The meeting runs on what is saved, so profile edits still in the boxes would be
        // silently left out of it.
        if (_profile.HasUnsavedEdits)
        {
            if (!_shell.Confirm($"“{_profile.Editing.Name}” has unsaved changes. Save them and start?", "Unsaved changes"))
                return;
            if (!_shell.Save()) return;
        }

        ShowOutcome("", problem: false);
        if (Host.StartMeeting(rehearse) is { } problem) ShowOutcome(problem, problem: true);
    }
}

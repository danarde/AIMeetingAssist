using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Providers;

namespace MeetingAssist.App.Main.Pages;

public partial class GetStartedPage : UserControl
{
    private readonly IShell _shell;
    private int _step;

    public GetStartedPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        ShowStep(0);
    }

    private IMainHost Host => _shell.Host;

    private StackPanel[] StepPanels => [Step1, Step2, Step3, Step4];

    /// <summary>
    /// The statuses on each step, read afresh whenever the page is shown: keys or a profile may
    /// have been saved on their own pages since the walkthrough was last open.
    /// </summary>
    public void Refresh()
    {
        if (!Host.Settings.WalkthroughShown)
        {
            Host.Settings.WalkthroughShown = true;
            Host.Settings.Save();
        }

        var config = AppConfig.From(Host.Secrets);
        KeysTitle.Text = AiProviders.InUse.Count == 1 ? "Add your key" : "Add your keys";
        KeyList.ItemsSource = AiProviders.InUse.Select(p =>
        {
            var (text, done) = Walkthrough.KeyStatus(p.DisplayName, config.KeyFor(p) is not null);
            var job = AiProviders.JobsOf(p);
            return new KeyRow(p.DisplayName, char.ToUpperInvariant(job[0]) + job[1..] + ".", p.KeysUrl,
                (done ? "✓  " : "") + text, (Brush)FindResource(done ? "Ok" : "Muted"));
        }).ToList();
        ShowDone(ProfileStep, Walkthrough.ProfileStatus(Host.Profiles.Load(Host.Settings.ProfileName)));

        FirstMeetingList.ItemsSource = Walkthrough.FirstMeeting(Host.Hotkeys.Bindings, Host.FailedHotkeys);
    }

    /// <summary>One provider's line in step two.</summary>
    private sealed record KeyRow(string Service, string Job, string KeysUrl, string Status, Brush Colour);

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 0, Walkthrough.Steps - 1);
        var panels = StepPanels;
        for (var i = 0; i < panels.Length; i++)
            panels[i].Visibility = i == _step ? Visibility.Visible : Visibility.Collapsed;

        StepCount.Text = $"GET STARTED · STEP {_step + 1} OF {Walkthrough.Steps}";
        StepBack.Visibility = _step == 0 ? Visibility.Hidden : Visibility.Visible;
        StepNext.Content = _step == Walkthrough.Steps - 1 ? "Go to Home" : "Next";
        Scroller.ScrollToTop();
    }

    private void ShowDone(TextBlock target, (string Text, bool Done) status)
    {
        target.Text = (status.Done ? "✓  " : "") + status.Text;
        target.Foreground = (Brush)FindResource(status.Done ? "Ok" : "Muted");
    }

    private void OnStepBack(object sender, RoutedEventArgs e) => ShowStep(_step - 1);

    private void OnStepNext(object sender, RoutedEventArgs e)
    {
        if (_step == Walkthrough.Steps - 1) _shell.Navigate(Section.Home);
        else ShowStep(_step + 1);
    }

    private void OnOpenSection(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: Section section }) _shell.Navigate(section);
    }

    private void OnOpenLink(object sender, RoutedEventArgs e) => Links.Open(sender, e);
}

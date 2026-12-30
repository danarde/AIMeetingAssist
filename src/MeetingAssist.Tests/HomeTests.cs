using MeetingAssist.App.Main;
using MeetingAssist.Core.Persistence;
using MeetingAssist.Core.Providers;
using static MeetingAssist.Tests.Doubles;

namespace MeetingAssist.Tests;

/// <summary>The main window's Home section: what it warns about, and how past meetings read.</summary>
public class HomeTests
{
    private static readonly WarningFacts AllWell = new();

    [Fact]
    public void Nothing_to_fix_means_no_warnings() =>
        Assert.Empty(HomeWarnings.From(AllWell));

    [Fact]
    public void A_missing_key_says_what_stops_working_and_where_to_add_it()
    {
        var warning = Assert.Single(HomeWarnings.From(AllWell with { MissingKeys = [GoogleProvider.Instance] }));

        Assert.Equal(Section.Keys, warning.FixIn);
        Assert.Equal("Open Keys", warning.FixLabel);
        Assert.StartsWith("No Google Gemini key: ", warning.Text);
        Assert.Contains("nothing will be transcribed", warning.Text);
        Assert.Contains("Ask cannot answer", warning.Text);
    }

    [Fact]
    public void With_two_providers_each_missing_key_names_only_its_own_job()
    {
        // The app must stay able to change provider: nothing on Home may assume there is one.
        var speech = new FakeSpeechProvider();
        var warnings = HomeWarnings.From(AllWell with
        {
            Transcription = speech,
            MissingKeys = [speech, GoogleProvider.Instance]
        });

        Assert.Equal("No Speech Co key: nothing will be transcribed.", warnings[0].Text);
        Assert.DoesNotContain("transcribed", warnings[1].Text);
        Assert.Contains("Ask cannot answer", warnings[1].Text);
    }

    [Fact]
    public void A_window_that_screen_sharing_can_see_comes_first()
    {
        var warnings = HomeWarnings.From(AllWell with
        {
            MissingKeys = [GoogleProvider.Instance],
            NotHidden = ["The overlay (affinity did not stick)"]
        });

        Assert.Equal("The overlay (affinity did not stick) is NOT hidden from screen sharing.", warnings[0].Text);
        Assert.Null(warnings[0].FixIn);
        Assert.Null(warnings[0].FixLabel);
    }

    [Fact]
    public void Hotkeys_taken_by_another_app_are_named()
    {
        var warning = Assert.Single(HomeWarnings.From(AllWell with { FailedHotkeys = ["Ctrl+Alt+R", "Ctrl+Alt+S"] }));

        Assert.Contains("Ctrl+Alt+R, Ctrl+Alt+S", warning.Text);
        Assert.Equal(Section.Hotkeys, warning.FixIn);
    }

    [Theory]
    [InlineData(true, "read WAV files")]
    [InlineData(false, "a WAV file is missing")]
    public void Playback_mode_is_never_on_by_surprise(bool ready, string expected) =>
        Assert.Contains(expected, Assert.Single(HomeWarnings.From(AllWell with
        {
            PlaybackMode = true,
            PlaybackReady = ready
        })).Text);

    [Theory]
    [InlineData("2026-10-07 14:02", "Today, 14:02")]
    [InlineData("2026-10-06 09:15", "Yesterday, 09:15")]
    [InlineData("2026-09-29 16:40", "Tue 29 Sep, 16:40")]
    [InlineData("2025-12-30 10:00", "30 Dec 2025, 10:00")]
    public void A_meeting_reads_as_when_it_started(string started, string expected) =>
        Assert.Equal(expected, MeetingRow.Started(DateTime.Parse(started), new DateTime(2026, 10, 7, 18, 0, 0)));

    [Theory]
    [InlineData(40, "under 1 min")]
    [InlineData(60, "1 min")]
    [InlineData(2_550, "42 min")]
    [InlineData(3_900, "1 h 05 min")]
    public void A_meeting_length_reads_in_minutes_then_hours(int seconds, string expected) =>
        Assert.Equal(expected, TranscriptExport.Duration(TimeSpan.FromSeconds(seconds)));
}

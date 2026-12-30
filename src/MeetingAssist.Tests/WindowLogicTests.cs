using MeetingAssist.App.Interop;
using MeetingAssist.App.Main;
using MeetingAssist.App.Overlay;
using MeetingAssist.App.Settings;
using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Persistence;
using MeetingAssist.Core.Profiles;
using MeetingAssist.Core.Session;

namespace MeetingAssist.Tests;

/// <summary>
/// Decisions the windows make, moved out of them so they can be tested. The bugs here were all in
/// code-behind, which no test reached.
/// </summary>
public class PanicStateTests
{
    [Fact]
    public void Panic_hides_everything_until_each_window_is_asked_for_again()
    {
        var panic = new PanicState();
        Assert.True(panic.MainMayShow && panic.OverlayMayShow);

        panic.Hide();
        panic.Hide();
        Assert.False(panic.MainMayShow || panic.OverlayMayShow);

        // Opening the main window says nothing about the overlay, which is what others may see.
        panic.MainOpened();
        Assert.True(panic.MainMayShow);
        Assert.False(panic.OverlayMayShow);
    }

    [Fact]
    public void The_next_meeting_has_its_overlay_back()
    {
        // It stayed hidden until the app was restarted, so that meeting ran with nothing on screen.
        var panic = new PanicState();
        panic.Hide();
        panic.MeetingStarted();

        Assert.True(panic.OverlayMayShow);
        Assert.False(panic.MainMayShow);
    }
}

public class DeviceChoicesTests
{
    private static readonly AudioDeviceInfo[] Devices = [new("a", "Speakers", true), new("b", "Headset", false)];

    [Fact]
    public void The_pinned_device_is_selected_and_stored_back()
    {
        var choices = new DeviceChoices(Devices, "b");

        Assert.Equal("Headset", choices.Labels[choices.Selected]);
        Assert.Equal("b", choices.IdAt(choices.Selected));
    }

    [Fact]
    public void A_pinned_device_that_is_unplugged_survives_a_save()
    {
        // Saving any page saves them all, so changing a hotkey on the train unpinned the headset.
        var choices = new DeviceChoices(Devices, "gone");

        Assert.Contains("not connected", choices.Labels[choices.Selected]);
        Assert.Equal("gone", choices.IdAt(choices.Selected));
    }

    [Fact]
    public void Nothing_pinned_follows_Windows()
    {
        var choices = new DeviceChoices(Devices, null);

        Assert.Equal(0, choices.Selected);
        Assert.Null(choices.IdAt(0));
        Assert.Null(choices.IdAt(-1));
    }
}

public sealed class ProfileEditorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MeetingAssistTests", Guid.NewGuid().ToString("N"));
    private readonly FakeShell _shell;
    private readonly ProfileEditor _editor;
    private readonly TypedFields _typed = new();

    public ProfileEditorTests()
    {
        _shell = new FakeShell(_folder);
        _editor = new ProfileEditor(_shell);
        _editor.Add(_typed);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void New_and_Duplicate_ask_before_dropping_unsaved_edits(bool duplicate)
    {
        _typed.Meeting = "typed for an hour";
        _shell.Answer = false;
        var before = _editor.Editing.Name;

        if (duplicate) _editor.Duplicate();
        else _editor.CreateNew();

        Assert.Equal(1, _shell.Confirmations);
        Assert.Equal("typed for an hour", _typed.Meeting);
        Assert.Equal(before, _editor.Editing.Name);
        Assert.False(_shell.Host.Profiles.Exists("next"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void New_and_Duplicate_open_the_profile_they_make(bool duplicate)
    {
        if (duplicate) _editor.Duplicate();
        else _editor.CreateNew();

        Assert.Equal(0, _shell.Confirmations);
        Assert.Equal("next", _editor.Editing.Name);
        Assert.Equal("next", _shell.Host.Settings.ProfileName);
        Assert.True(File.Exists(Path.Combine(_folder, "settings.json")));
    }

    private sealed class TypedFields : IProfileFields
    {
        public string Meeting { get; set; } = "";
        public void Show(ContextProfile profile) => Meeting = profile.Meeting;
        public void CopyTo(ContextProfile profile) => profile.Meeting = Meeting;
        public bool DiffersFrom(ContextProfile profile) => Meeting != profile.Meeting;
    }

    private sealed class FakeShell(string folder) : IShell
    {
        public bool Answer { get; set; } = true;
        public int Confirmations { get; private set; }
        public IMainHost Host { get; } = new FakeHost(folder);

        public bool Confirm(string message, string title)
        {
            Confirmations++;
            return Answer;
        }

        public string? Prompt(string message, string title) => "next";
        public void Navigate(Section section) { }
        public void Status(string message) { }
        public void Warn(string message) => Assert.Fail(message);
        public bool Save() => true;
        public void RefreshHome() { }
    }

    private sealed class FakeHost(string folder) : IMainHost
    {
        public AppSettings Settings { get; } = new() { File = Path.Combine(folder, "settings.json") };
        public ProfileLibrary Profiles { get; } = new(Path.Combine(folder, "profiles"));
        public void ReloadConfiguration() { }

        public OverlaySettings Overlay => throw new NotSupportedException();
        public HotkeySettings Hotkeys => throw new NotSupportedException();
        public SecretStore Secrets => throw new NotSupportedException();
        public string StorageDescription => "";
        public bool SessionRunning => false;
        public SessionState State => SessionState.Idle;
        public bool Rehearsing => false;
        public IReadOnlyList<string> FailedHotkeys => [];
        public string TranscriptFolder => folder;
        public IReadOnlyList<HomeWarning> Warnings() => [];
        public IReadOnlyList<MeetingSummary> Meetings() => [];
        public (string? Path, string? Problem) ExportTranscript(Guid meetingId) => (null, null);
        public Task<string?> DeleteMeetingAsync(Guid meetingId) => Task.FromResult<string?>(null);
        public string? StartMeeting(bool rehearse) => null;
        public Task StopMeetingAsync() => Task.CompletedTask;
        public void ApplyHotkeys() { }
        public void ApplyOverlayPreset(int index) { }
    }
}

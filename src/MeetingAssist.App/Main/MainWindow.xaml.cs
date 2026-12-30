using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MeetingAssist.App.Interop;
using MeetingAssist.App.Main.Pages;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Providers;
using MeetingAssist.Core.Session;
using Serilog;

namespace MeetingAssist.App.Main;

/// <summary>
/// The app's one window: a sidebar of sections and the page for the one chosen. It lives for the
/// life of the app; closing it hides it to the tray, and a meeting hides it while the overlay is
/// up. The pages themselves are controls under <c>Pages/</c>; this class only navigates between
/// them, saves them together and owns the status line and the dialogs.
///
/// Two behaviours are not obvious from the XAML and matter:
///
/// * The window is <b>capture-excluded like the overlay</b>. Left open during a screen share it
///   would leak the profile, the meeting notes and a masked key — considerably more than the
///   overlay ever shows — so it gets the same treatment, and panic hide hides it.
/// * <b>Nothing is written as you type.</b> Save applies everything at once, so a stray
///   keystroke cannot reconfigure a meeting that is in progress. Choosing a profile is the
///   exception: it is a choice of what to run next, not an edit.
/// </summary>
public partial class MainWindow : Window, IShell
{
    private readonly Dictionary<Section, (RadioButton Nav, UserControl Page)> _sections;
    private readonly ProfileEditor _profile;
    private readonly Dialogs _dialogs;
    private readonly HomePage _home;
    private readonly HistoryPage _history;
    private readonly GetStartedPage _getStarted;
    private readonly ISettingsPage[] _settingsPages;

    private bool _closing;

    /// <summary>Set when a warning is shown during a save, so "Saved." does not cover it.</summary>
    private bool _warned;

    public MainWindow(IMainHost host)
    {
        Host = host;
        InitializeComponent();

        // The theme puts WPF's dark control styles into Resources. Set in the XAML it would come
        // first, and the XAML's own Resources would then replace them: every ComboBox and text
        // box on the pages would fall back to light chrome. ThemeMode is still marked
        // experimental; Dialogs relies on it the same way.
#pragma warning disable WPF0001
        ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        _dialogs = new Dialogs(this);

        _profile = new ProfileEditor(this);
        var actions = new MeetingActions(this);

        _home = new HomePage(this, _profile, actions);
        _history = new HistoryPage(this, actions);
        _getStarted = new GetStartedPage(this);
        var profilePage = new ProfilePage(this, _profile);
        var devices = new DevicesPage(this);
        var keys = new KeysPage(this);
        var hotkeys = new HotkeysPage(this);
        var overlay = new OverlayPage(this);
        var rehearsal = new RehearsalPage(this, _profile, () => keys.KeyToTest(GoogleProvider.Instance));
        var playback = new PlaybackPage(this);
        var general = new GeneralPage(this);

        _settingsPages = [devices, keys, hotkeys, overlay, rehearsal, playback, general];

        _sections = new()
        {
            [Section.Home] = (NavHome, _home),
            [Section.History] = (NavHistory, _history),
            [Section.GetStarted] = (NavGetStarted, _getStarted),
            [Section.Profile] = (NavProfile, profilePage),
            [Section.Devices] = (NavDevices, devices),
            [Section.Keys] = (NavKeys, keys),
            [Section.Hotkeys] = (NavHotkeys, hotkeys),
            [Section.Overlay] = (NavOverlay, overlay),
            [Section.Rehearsal] = (NavRehearsal, rehearsal),
            [Section.Playback] = (NavPlayback, playback),
            [Section.General] = (NavGeneral, general)
        };

        foreach (var (section, (nav, page)) in _sections)
        {
            page.Visibility = Visibility.Collapsed;
            Pages.Children.Add(page);
            nav.Checked += (_, _) => ShowSection(section);
        }

        SourceInitialized += (_, _) =>
        {
            var hwnd = WindowInterop.HandleOf(this);
            var (ok, detail) = WindowInterop.TryExcludeFromCapture(hwnd);

            if (ok)
            {
                Log.Information("Main window capture exclusion active: {Detail}", detail);
            }
            else
            {
                NotHiddenReason = detail;
                Log.Error("Main window is NOT hidden from screen sharing: {Detail}", detail);
            }
        };

        // Home is current whenever it is looked at: a meeting may have ended, or a hotkey been
        // taken by another app, since it was last shown.
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshHome(); };

        LoadSettings();

        var config = AppConfig.From(host.Secrets);
        Navigate(Walkthrough.OpensAtStart(host.Settings.WalkthroughShown,
            hasEveryKey: AiProviders.InUse.All(p => config.KeyFor(p) is not null))
            ? Section.GetStarted
            : Section.Home);
    }

    public IMainHost Host { get; }

    /// <summary>Why capture exclusion failed for this window, or null when it holds.</summary>
    public string? NotHiddenReason { get; private set; }

    // ------------------------------------------------------------------ sections

    public void Navigate(Section section) => _sections[section].Nav.IsChecked = true;

    private void ShowSection(Section section)
    {
        foreach (var (key, (_, page)) in _sections)
            page.Visibility = key == section ? Visibility.Visible : Visibility.Collapsed;

        // Home, History and Get started are not settings: nothing on them waits for Save.
        SaveBar.Visibility = section is Section.Home or Section.History or Section.GetStarted
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (section == Section.GetStarted) _getStarted.Refresh();
    }

    // ------------------------------------------------------------------ home

    /// <summary>Warnings, past meetings and the session state, read afresh from the host.</summary>
    public void RefreshHome()
    {
        var now = DateTime.Now;
        var meetings = Host.Meetings().Select(m => MeetingRow.From(m, now)).ToList();
        _home.Show(meetings);
        _history.Show(meetings);

        ShowSessionState();
    }

    /// <summary>The session's state, wherever it shows: the sidebar, and Home's buttons.</summary>
    public void ShowSessionState()
    {
        var state = Host.State;
        StateDot.Fill = StateColour(state);
        StateText.Text = Host.Rehearsing ? $"{state} · rehearsal" : state.ToString();

        _home.ShowSessionState();
        _history.CanExport = !Host.SessionRunning;
    }

    /// <summary>A line under the start buttons: how the last start or stop went.</summary>
    public void ShowOutcome(string message, bool problem) => _home.ShowOutcome(message, problem);

    /// <summary>The tray icon's colours, so the dot means the same thing in both places.</summary>
    private static Brush StateColour(SessionState state) => new SolidColorBrush(state switch
    {
        SessionState.Recording => Color.FromRgb(0x3F, 0xC1, 0x6A),
        SessionState.Paused => Color.FromRgb(0xA7, 0x8B, 0xFA),
        SessionState.Thinking => Color.FromRgb(0x5B, 0x9D, 0xF0),
        SessionState.Degraded => Color.FromRgb(0xE0, 0xA0, 0x30),
        SessionState.Error => Color.FromRgb(0xE0, 0x50, 0x50),
        _ => Color.FromRgb(0x90, 0x96, 0xA0)
    });

    // ------------------------------------------------------------------ saving

    private void LoadSettings()
    {
        foreach (var page in _settingsPages) page.Load();
    }

    private void OnSave(object sender, RoutedEventArgs e) => Save();

    /// <summary>Writes every section, and reports whether it all went through.</summary>
    public bool Save()
    {
        _warned = false;
        try
        {
            if (!_profile.Save()) Warn("Could not write the profile.");

            foreach (var page in _settingsPages) page.Save();

            Host.Settings.ProfileName = _profile.Editing.Name;
            Host.Settings.Save();

            // Reloading rebuilds the transcriber, the assistant and the active profile from what
            // is now on disk. It is refused while a session runs: swapping the profile mid-Ask
            // would change the prompt prefix and quietly break caching, and swapping the
            // transcriber would drop in-flight audio.
            Host.ReloadConfiguration();

            if (!_warned)
            {
                Status(Host.SessionRunning
                    ? "Saved. The meeting in progress keeps its current profile, devices and keys until it ends."
                    : "Saved.");
            }

            // Every page shows what was actually stored: typed keys leave their boxes, a rejected
            // hotkey returns to the one in force, an out-of-range size to its clamped value.
            LoadSettings();
            RefreshHome();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save settings");
            Warn($"Could not save: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ status and dialogs

    public void Status(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = Palette.Of("Muted");
    }

    /// <summary>
    /// A problem the user needs to see, shown in the status bar rather than a message box, for
    /// the reason given on <see cref="Dialogs"/>.
    /// </summary>
    public void Warn(string message)
    {
        _warned = true;

        // The status bar is one line; a multi-line warning would simply be clipped.
        StatusText.Text = string.Join(" ", message.Split(
            '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        StatusText.Foreground = Palette.Of("Warn");
        Log.Warning("Main window: {Message}", message);
    }

    public bool Confirm(string message, string title) => _dialogs.Confirm(message, title);

    public string? Prompt(string message, string title) => _dialogs.Prompt(message, title);

    // ------------------------------------------------------------------ chrome

    /// <summary>Lets the window actually close: only quitting the app does.</summary>
    public void AllowClose() => _closing = true;

    /// <summary>
    /// Panic hide (FR-8.4): instantaneous and unconditional. An open dialog is cancelled rather
    /// than left on screen waiting for an answer. Nothing typed is lost; the window is hidden,
    /// not closed.
    /// </summary>
    public void PanicHide()
    {
        _dialogs.CloseOpen();
        Hide();
    }

    /// <summary>The close button hides to the tray: the app keeps running, and so do its hotkeys.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }
}

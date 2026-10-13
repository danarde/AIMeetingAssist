namespace MeetingAssist.App.Main;

/// <summary>
/// What a page may ask of the window around it. The pages never reach each other: anything
/// that crosses pages goes through here, through <see cref="ProfileEditor"/>, or through the
/// host.
/// </summary>
public interface IShell
{
    IMainHost Host { get; }

    void Navigate(Section section);

    /// <summary>A line in the save bar: what just happened.</summary>
    void Status(string message);

    /// <summary>A problem, in the save bar rather than a message box (see <see cref="Dialogs"/>).</summary>
    void Warn(string message);

    /// <summary>True when the user accepts.</summary>
    bool Confirm(string message, string title);

    /// <summary>A one-line answer, or null if it was cancelled or left empty.</summary>
    string? Prompt(string message, string title);

    /// <summary>Writes every page of settings, as the Save button does. False if it failed.</summary>
    bool Save();

    /// <summary>Home and History, read afresh: warnings, meetings, the session's state.</summary>
    void RefreshHome();
}

/// <summary>
/// A page of settings. Nothing is written as you type: <see cref="Load"/> shows what is stored,
/// and <see cref="Save"/> writes the page back into the host's settings objects when the window
/// saves them all at once.
/// </summary>
public interface ISettingsPage
{
    void Load();

    void Save();
}

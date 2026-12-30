namespace MeetingAssist.App.Overlay;

/// <summary>
/// What panic hide (FR-8.4) keeps off the screen, and until when. Pressing it again never
/// reveals anything: only acts that ask for a window do.
///
/// * The main window stays down until it is opened on purpose, rather than reappearing by itself
///   when the meeting ends.
/// * The overlay stays hidden for the rest of that meeting. Starting another brings it back:
///   it used to stay away for the life of the process, so the next meeting ran with the main
///   window hidden as usual and nothing on screen at all.
/// </summary>
public sealed class PanicState
{
    public bool MainMayShow { get; private set; } = true;

    public bool OverlayMayShow { get; private set; } = true;

    public void Hide() => MainMayShow = OverlayMayShow = false;

    public void MainOpened() => MainMayShow = true;

    public void MeetingStarted() => OverlayMayShow = true;
}

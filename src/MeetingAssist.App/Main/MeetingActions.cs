using System.Diagnostics;
using System.IO;
using Serilog;

namespace MeetingAssist.App.Main;

/// <summary>
/// Export and Delete for a past meeting, the same on Home and in History. A problem is shown on
/// both pages at once (<see cref="ProblemChanged"/>), so the line is current wherever it is read.
/// </summary>
public sealed class MeetingActions(IShell shell)
{
    private IMainHost Host => shell.Host;

    /// <summary>What went wrong with the last action, or null when it worked.</summary>
    public event Action<string?>? ProblemChanged;

    public void Export(MeetingRow row)
    {
        var (path, problem) = Host.ExportTranscript(row.Id);
        ProblemChanged?.Invoke(problem);

        // Shown selected in its folder: from there it can be opened, or dragged into a chat.
        if (path is not null) Explore($"/select,\"{path}\"");
    }

    public async Task DeleteAsync(MeetingRow row)
    {
        var what = row.Type.Length > 0 ? row.Type.ToLowerInvariant() : "meeting";
        if (!shell.Confirm(
                $"Delete the {what} of {row.When} ({row.Profile}, {row.Lines} lines)? Its transcript "
                + "is removed from History and cannot be recovered. A file you already exported stays.",
                "Delete meeting"))
            return;

        try
        {
            var problem = await Host.DeleteMeetingAsync(row.Id);
            ProblemChanged?.Invoke(problem);
            if (problem is null) shell.Status($"Deleted the {what} of {row.When}.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not delete meeting {Meeting}", row.Id);
            ProblemChanged?.Invoke($"The meeting could not be deleted: {ex.Message}");
        }

        shell.RefreshHome();
    }

    public void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Host.TranscriptFolder);
            Explore($"\"{Host.TranscriptFolder}\"");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open the export folder");
            ProblemChanged?.Invoke($"Could not open {Host.TranscriptFolder}: {ex.Message}");
        }
    }

    private void Explore(string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open Explorer");
            ProblemChanged?.Invoke($"The file was written, but Explorer could not be opened: {ex.Message}");
        }
    }
}

using System.Collections.ObjectModel;
using System.Windows.Controls;
using MeetingAssist.App.Interop;

namespace MeetingAssist.App.Main.Pages;

/// <summary>
/// One editable hotkey row. <see cref="Kind"/> is the enum saving writes back to
/// <c>hotkeys.json</c>; <see cref="Action"/> is only the display label the grid binds to, so
/// relabeling an action can never break the save path the way a reverse string lookup would.
/// </summary>
public sealed class HotkeyRow(HotkeyAction kind, string action, string combo, string note)
{
    public HotkeyAction Kind { get; } = kind;
    public string Action { get; } = action;
    public string Combo { get; set; } = combo;
    public string Note { get; } = note;
}

public partial class HotkeysPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;
    private readonly ObservableCollection<HotkeyRow> _hotkeys = [];

    public HotkeysPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        HotkeyList.ItemsSource = _hotkeys;
    }

    private IMainHost Host => _shell.Host;

    public void Load()
    {
        _hotkeys.Clear();

        var failed = Host.FailedHotkeys;
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var combo = Host.Hotkeys.Bindings.TryGetValue(action.ToString(), out var value) ? value : "";
            var note = failed.Contains(combo, StringComparer.OrdinalIgnoreCase)
                ? "in use by another app"
                : "";
            _hotkeys.Add(new HotkeyRow(action, Describe(action), combo, note));
        }

        HotkeyNotice.Text = failed.Count > 0
            ? $"Not registered — another application already owns: {string.Join(", ", failed)}"
            : "All hotkeys are registered.";
    }

    public void Save()
    {
        var rejected = new List<string>();

        foreach (var row in _hotkeys)
        {
            var combo = row.Combo.Trim();

            // A rejected combination leaves the old one in place. Accepting it would unbind the
            // action, and an action that silently stops working mid-meeting is the failure
            // FR-8.1 exists to prevent.
            if (!HotkeyCombo.TryParse(combo, out _, out _))
            {
                rejected.Add($"{row.Action} (“{combo}”)");
                continue;
            }

            Host.Hotkeys.Bindings[row.Kind.ToString()] = combo;
        }

        Host.Hotkeys.Save();
        Host.ApplyHotkeys();

        if (rejected.Count > 0)
            _shell.Warn("These are not valid combinations and were left unchanged:\n\n"
                        + string.Join("\n", rejected)
                        + "\n\nEvery combination needs at least one modifier, for example Ctrl+Alt+G.");
    }

    private static string Describe(HotkeyAction action) => action switch
    {
        HotkeyAction.AskNarrow => "Ask (narrow)",
        HotkeyAction.AskWide => "Ask (wide)",
        HotkeyAction.ToggleOverlay => "Show/hide overlay",
        HotkeyAction.PanicHide => "Panic hide",
        HotkeyAction.CyclePreset => "Cycle position",
        HotkeyAction.ToggleSession => "Start/stop session",
        HotkeyAction.TogglePause => "Pause/resume session",
        HotkeyAction.MockNext => "Mock: next line",
        HotkeyAction.Quit => "Quit",
        _ => action.ToString()
    };
}

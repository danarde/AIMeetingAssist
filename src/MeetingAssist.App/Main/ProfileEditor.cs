using MeetingAssist.Core.Profiles;

namespace MeetingAssist.App.Main;

/// <summary>A page that shows some of the fields of the profile being edited.</summary>
public interface IProfileFields
{
    void Show(ContextProfile profile);

    /// <summary>Writes what is typed into <paramref name="profile"/>.</summary>
    void CopyTo(ContextProfile profile);

    bool DiffersFrom(ContextProfile profile);
}

/// <summary>
/// The profile open for editing. Its fields are spread over two pages, Profile and the brief on
/// Rehearsal, and Home has a picker of its own, so all of them go through this rather than
/// through each other.
///
/// Opening a profile, by choosing, creating, pasting or deleting one, also makes it the one the
/// next meeting uses: there is no Save on Home to press. Editing its fields does not; that waits
/// for Save, like every other setting.
/// </summary>
public sealed class ProfileEditor
{
    private readonly IShell _shell;
    private readonly List<IProfileFields> _fields = [];

    public ProfileEditor(IShell shell)
    {
        _shell = shell;
        Editing = Host.Profiles.Load(Host.Settings.ProfileName);
    }

    private IMainHost Host => _shell.Host;

    public ContextProfile Editing { get; private set; }

    /// <summary>
    /// Another profile is open, one was added or removed, or a choice was declined: the pickers
    /// show <see cref="Choices"/> again.
    /// </summary>
    public event Action? Changed;

    /// <summary>What a picker lists, and which of them it shows selected.</summary>
    public (IReadOnlyList<string> Names, string Selected) Choices()
    {
        var names = Host.Profiles.Names().ToList();
        if (names.Count == 0) names.Add(Editing.Name);
        return (names, names.Contains(Editing.Name) ? Editing.Name : names[0]);
    }

    public void Add(IProfileFields fields)
    {
        _fields.Add(fields);
        fields.Show(Editing);
    }

    public bool HasUnsavedEdits => _fields.Any(f => f.DiffersFrom(Editing));

    /// <summary>The profile as it is typed now, saved or not.</summary>
    public ContextProfile Draft()
    {
        var draft = new ContextProfile { Name = Editing.Name };
        foreach (var fields in _fields) fields.CopyTo(draft);
        return draft;
    }

    /// <summary>
    /// Asks before unsaved edits are dropped: switching away without asking would lose them
    /// silently, which is the one thing a window must never do. False when the user keeps them.
    /// </summary>
    public bool MayDiscardEdits() =>
        !HasUnsavedEdits
        || _shell.Confirm($"Discard the unsaved changes to “{Editing.Name}”?", "Unsaved changes");

    /// <summary>A profile picked in either picker.</summary>
    public void Choose(string name)
    {
        if (name == Editing.Name) return;

        if (MayDiscardEdits()) Open(Host.Profiles.Load(name));
        else Changed?.Invoke();
    }

    /// <summary>
    /// A new profile from the sample, or a copy of the one open. Either opens in place of the one
    /// being edited, so it asks about unsaved edits first, as switching does.
    /// </summary>
    public void CreateNew()
    {
        if (!MayDiscardEdits()) return;
        if (_shell.Prompt("Name for the new profile:", "New profile") is not { } name) return;

        if (Host.Profiles.Exists(name))
        {
            _shell.Warn($"A profile called “{name}” already exists.");
            return;
        }

        var profile = ContextProfile.Sample();
        profile.Name = ProfileLibrary.Sanitize(name);

        if (!Host.Profiles.Save(profile))
        {
            _shell.Warn("Could not write the new profile.");
            return;
        }

        Open(profile);
        _shell.Status($"Created “{profile.Name}”.");
    }

    /// <inheritdoc cref="CreateNew"/>
    public void Duplicate()
    {
        if (!MayDiscardEdits()) return;

        var current = Editing.Name;
        if (_shell.Prompt($"Copy “{current}” to:", "Duplicate profile") is not { } name) return;

        if (Host.Profiles.Duplicate(current, name) is not { } copy)
        {
            _shell.Warn($"Could not create “{name}” — the name may already be taken.");
            return;
        }

        Open(copy);
        _shell.Status($"Duplicated to “{copy.Name}”.");
    }

    /// <summary>Shows <paramref name="profile"/> for editing and makes it the active one.</summary>
    public void Open(ContextProfile profile)
    {
        Editing = profile;
        foreach (var fields in _fields) fields.Show(profile);
        Changed?.Invoke();

        Host.Settings.ProfileName = profile.Name;
        Host.Settings.Save();
        Host.ReloadConfiguration();
    }

    /// <summary>Writes what is typed to the profile's file. False if it could not.</summary>
    public bool Save()
    {
        foreach (var fields in _fields) fields.CopyTo(Editing);
        return Host.Profiles.Save(Editing);
    }
}

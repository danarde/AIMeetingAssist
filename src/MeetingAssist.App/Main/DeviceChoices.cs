using MeetingAssist.Core.Audio;

namespace MeetingAssist.App.Main;

/// <summary>
/// What a device box lists and which device each entry stands for. Kept out of the page so it can
/// be tested without a window or a sound card.
/// </summary>
public sealed class DeviceChoices
{
    private readonly List<(string Label, string? Id)> _entries = [("Windows default (recommended)", null)];

    /// <param name="pinnedId">The device chosen earlier, or null to follow Windows.</param>
    public DeviceChoices(IEnumerable<AudioDeviceInfo> devices, string? pinnedId)
    {
        _entries.AddRange(devices.Select(d => (d.Display, (string?)d.Id)));

        // A pinned headset that is unplugged stays listed and selected. Showing the default in its
        // place meant that saving anything at all on any page quietly unpinned it.
        if (pinnedId is not null && _entries.All(e => e.Id != pinnedId))
            _entries.Add(("Your pinned device (not connected now)", pinnedId));

        Selected = pinnedId is null ? 0 : _entries.FindIndex(e => e.Id == pinnedId);
    }

    public IReadOnlyList<string> Labels => _entries.Select(e => e.Label).ToList();

    public int Selected { get; }

    /// <summary>The device id to store for an entry; null follows the Windows default.</summary>
    public string? IdAt(int index) => index >= 0 && index < _entries.Count ? _entries[index].Id : null;
}

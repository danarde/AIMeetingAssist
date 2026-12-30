using MeetingAssist.Core.Audio;
using static MeetingAssist.Tests.Doubles;

namespace MeetingAssist.Tests;

/// <summary>
/// The other side's audio when the playback device changes mid-meeting. Windows reports no error
/// for a loopback capture left on the old device, so no failure test could have found this.
/// </summary>
public class DeviceFollowingSourceTests
{
    private static async Task Read(IAudioSource source, List<TimeSpan> frames, CancellationToken ct)
    {
        try
        {
            await foreach (var frame in source.ReadAsync(ct)) lock (frames) frames.Add(frame.Offset);
        }
        catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task A_changed_device_is_opened_and_a_moment_without_one_is_not_a_change()
    {
        string? current = "speakers";
        var opened = new List<string?>();
        var source = new DeviceFollowingSource(AudioChannelKind.Loopback, () => current, () =>
        {
            lock (opened) opened.Add(current);
            return new SilentSource(AudioChannelKind.Loopback);
        }, TimeSpan.FromMilliseconds(20));

        using var stop = new CancellationTokenSource();
        var frames = new List<TimeSpan>();
        var reading = Read(source, frames, stop.Token);

        await Task.Delay(100);
        Assert.Equal(["speakers"], opened);

        current = null;
        await Task.Delay(100);
        Assert.Equal(["speakers"], opened);

        current = "headset";
        await Until(() => { lock (opened) return opened.Count == 2; });
        Assert.Equal("headset", opened[1]);

        int before;
        lock (frames) before = frames.Count;
        await Until(() => { lock (frames) return frames.Count > before; }, "audio from the new device");

        await stop.CancelAsync();
        await reading.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_device_that_fails_or_ends_is_passed_on_to_the_session()
    {
        // The session is what retries and reports a failure; this must not hide one from it.
        var failing = new DeviceFollowingSource(
            AudioChannelKind.Loopback, () => "a", () => new ExplodingSource(AudioChannelKind.Loopback));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Read(failing, [], default));

        var ending = new DeviceFollowingSource(AudioChannelKind.Loopback, () => "a",
            () => new SpeakingSource(AudioChannelKind.Loopback, [new Said(1, 0)], then: After.Ends));
        await Read(ending, [], default).WaitAsync(TimeSpan.FromSeconds(5));
    }
}

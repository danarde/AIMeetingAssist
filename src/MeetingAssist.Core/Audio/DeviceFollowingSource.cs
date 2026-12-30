using System.Runtime.CompilerServices;
using Serilog;

namespace MeetingAssist.Core.Audio;

/// <summary>
/// Keeps a channel on the device Windows is using, by opening it again when that changes.
///
/// Windows can move a microphone stream to a new default device by itself, but not a loopback
/// one, and the old device raises no error: it is still there, playing nothing. Putting on a
/// headset during a call therefore silenced the other side for the rest of the meeting, with the
/// indicator still on Recording.
/// </summary>
/// <param name="currentDevice">The id of the device to be on now, or null when it cannot be told.</param>
/// <param name="open">Opens a capture of that device.</param>
public sealed class DeviceFollowingSource(
    AudioChannelKind channel,
    Func<string?> currentDevice,
    Func<IAudioSource> open,
    TimeSpan? checkEvery = null) : IAudioSource
{
    private readonly TimeSpan _checkEvery = checkEvery ?? TimeSpan.FromSeconds(2);
    private IAudioSource? _source;

    public AudioChannelKind Channel => channel;

    public string Description => _source?.Description ?? $"{channel} (not started)";

    public async IAsyncEnumerable<AudioFrame> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            using var moved = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watching = WatchAsync(currentDevice(), moved);

            _source = open();
            var frames = _source.ReadAsync(moved.Token).GetAsyncEnumerator(moved.Token);
            try
            {
                while (true)
                {
                    try
                    {
                        if (!await frames.MoveNextAsync().ConfigureAwait(false)) break;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        break; // The device changed, not the meeting.
                    }
                    yield return frames.Current;
                }
            }
            finally
            {
                await frames.DisposeAsync().ConfigureAwait(false);
            }

            // Before the watcher is stopped, since stopping it cancels the same token.
            var deviceChanged = moved.IsCancellationRequested;
            await moved.CancelAsync().ConfigureAwait(false);
            await watching.ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            if (!deviceChanged) yield break; // The source came to its own end.
        }
    }

    private async Task WatchAsync(string? opened, CancellationTokenSource moved)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_checkEvery, moved.Token).ConfigureAwait(false);

                // Null is "none right now", as while one device replaces another: wait for the next.
                if (currentDevice() is not { } now || now == opened) continue;

                Log.Information("{Channel}: the audio device changed, capturing the new one", channel);
                await moved.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException) { /* capture ended */ }
    }
}

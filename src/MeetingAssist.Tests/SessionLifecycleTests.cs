using System.Runtime.CompilerServices;
using MeetingAssist.Core.Assistant;
using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Profiles;
using MeetingAssist.Core.Session;
using MeetingAssist.Core.Transcription;
using static MeetingAssist.Tests.Doubles;

namespace MeetingAssist.Tests;

/// <summary>
/// Things that overlap: a start during a stop, an Ask during an Ask, a device failing with lines
/// still on their way. Each was tested only one at a time, which is why these bugs were not seen.
/// </summary>
public class SessionLifecycleTests
{
    private static MeetingSession Build(
        ITranscriber provider, Func<AudioChannelKind, IAudioSource> source, IAssistant? assistant = null, TimeSpan? drain = null) =>
        new(ContextProfile.Sample(), provider, assistant ?? new StubAssistant("- noted"),
            new TranscriptionOptions { RetryDelay = TimeSpan.FromMilliseconds(20) }, new SegmenterOptions(),
            (channel, _) => source(channel))
        {
            FlushTimeout = TimeSpan.FromMilliseconds(100),
            DeviceRetryDelay = TimeSpan.FromMilliseconds(20),
            DeviceSettleTime = TimeSpan.FromMilliseconds(80),
            DrainTimeout = drain ?? TimeSpan.FromSeconds(5)
        };

    private static Func<AudioChannelKind, IAudioSource> OneLine(int number) => channel =>
        channel == AudioChannelKind.Loopback
            ? new SpeakingSource(channel, [new Said(number, 0)])
            : new EmptySource(channel);

    [Fact]
    public async Task Starting_while_the_last_meeting_is_finishing_does_not_mix_the_two()
    {
        var gate = new TaskCompletionSource();
        var provider = new SimulatedProvider { Hold = gate.Task };
        var opened = 0;
        using var session = Build(provider, channel => channel == AudioChannelKind.Loopback && opened++ == 0
            ? new SpeakingSource(channel, [new Said(1, 0)])
            : new EmptySource(channel));

        session.Start();
        var first = session.SessionId;
        await Until(() => provider.Requests.Count == 1);

        var stopping = session.StopAsync();
        Assert.True(session.IsRunning);
        Assert.True(session.IsStopping);
        Assert.Same(stopping, session.StopAsync());

        // All of these used to take effect on the meeting being finished.
        session.Start();
        await session.PauseAsync();
        await session.ResumeAsync();
        Assert.Equal(first, session.SessionId);

        gate.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("line 1.", Assert.Single(session.Transcript.All()).Text);
        Assert.False(session.IsRunning);
        Assert.False(session.IsStopping);

        session.Start();
        Assert.NotEqual(first, session.SessionId);
        Assert.Empty(session.Transcript.All());
        await session.StopAsync();
    }

    [Fact]
    public async Task Lines_heard_before_a_device_failed_reach_this_meeting_and_not_the_next()
    {
        var gate = new TaskCompletionSource();
        var provider = new SimulatedProvider { Hold = gate.Task };
        var opened = 0;
        using var session = Build(provider, channel => channel == AudioChannelKind.Loopback && opened++ == 0
            ? new SpeakingSource(channel, [new Said(1, 0)], then: After.Fails)
            : new EmptySource(channel));

        session.Start();
        await Until(() => opened >= 2, "the device was opened again");
        Assert.Equal(1, session.Backlog.Count);

        var stopping = session.StopAsync();
        await Task.Delay(50);
        Assert.False(stopping.IsCompleted, "the stop did not wait for the failed device's lines");

        gate.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("line 1.", Assert.Single(session.Transcript.All()).Text);
        Assert.Equal(0, session.LinesLost);
    }

    [Fact]
    public async Task Lines_that_never_made_it_are_counted_for_the_whole_meeting()
    {
        var provider = new SimulatedProvider { Fails = _ => new TranscriptionException("refused", isPermanent: true) };
        using var session = Build(provider, OneLine(1));

        session.Start();
        await Until(() => session.LinesLost == 1);
        await session.PauseAsync();
        await session.ResumeAsync();
        await Until(() => session.LinesLost == 2);

        await session.StopAsync();
        Assert.Equal(2, session.LinesLost);
        Assert.Equal(0, session.LastAbandoned);
    }

    [Fact]
    public async Task An_outage_is_ridden_out()
    {
        var down = true;
        var provider = new SimulatedProvider
        {
            Fails = _ => down ? new TranscriptionException("simulated answered 503", isPermanent: false) : null
        };
        using var session = Build(provider, OneLine(1));

        session.Start();
        await Until(() => provider.Requests.Count >= 3);
        Assert.Empty(session.Transcript.All());

        down = false;
        await Until(() => session.Transcript.Count == 1, "the line arrived after the outage");
        await session.StopAsync();
        Assert.Equal(0, session.LinesLost);
    }

    [Fact]
    public async Task A_superseded_Ask_does_not_end_the_state_of_the_one_that_replaced_it()
    {
        var assistant = new HeldAssistant();
        using var session = Build(new SimulatedProvider(), OneLine(1), assistant);
        session.Start();
        await session.SettleTranscriptAsync(default);
        await Until(() => session.Transcript.Count == 1);

        using var cancelFirst = new CancellationTokenSource();
        var first = Collect(session.AskAsync(TimeSpan.FromSeconds(60), cancelFirst.Token));
        await Until(() => assistant.Asked == 1);
        var second = Collect(session.AskAsync(TimeSpan.FromSeconds(60), default));
        await Until(() => assistant.Asked == 2);

        await cancelFirst.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(SessionState.Thinking, session.State);

        assistant.Answer();
        Assert.Equal("- noted", await second);
        Assert.Equal(SessionState.Recording, session.State);
        await session.StopAsync();
    }

    [Fact]
    public async Task An_Ask_dropped_at_its_first_words_does_not_leave_the_state_on_Thinking()
    {
        // The first words can be the note that the transcript is behind, which came before
        // anything put the state back.
        var gate = new TaskCompletionSource();
        using var session = Build(new SimulatedProvider { Hold = gate.Task }, OneLine(1));
        session.Start();
        await Until(() => session.Backlog.Count == 1);

        await foreach (var chunk in session.AskAsync(TimeSpan.FromSeconds(60), default))
        {
            Assert.StartsWith("- Note: 1 line(s)", chunk);
            break;
        }

        Assert.NotEqual(SessionState.Thinking, session.State);
        gate.SetResult();
        await session.StopAsync();
    }

    private sealed class HeldAssistant : IAssistant
    {
        private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);
        public string Name => "held";
        public string ModelId => "held-1";
        public AssistUsage? LastUsage => null;
        public void Answer() => _answer.TrySetResult();

        public async IAsyncEnumerable<string> AskAsync(AssistRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Interlocked.Increment(ref _asked);
            await _answer.Task.WaitAsync(ct);
            yield return "- noted";
        }
    }
}

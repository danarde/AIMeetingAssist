using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Session;
using MeetingAssist.Core.Transcription;
using static MeetingAssist.Tests.Doubles;

namespace MeetingAssist.Tests;

/// <summary>What happens to each line between being heard and being in the transcript.</summary>
public class ChannelPipelineTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static Exception Outage() => new TranscriptionException("simulated answered 503", isPermanent: false);
    private static Exception Refusal() => new TranscriptionException("simulated answered 400", isPermanent: true);

    private sealed class Run : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();

        public Run(SimulatedProvider provider, JoinOptions join, After then, params Said[] lines)
        {
            Pipeline = new ChannelPipeline(
                new SpeakingSource(AudioChannelKind.Loopback, lines, then: then),
                new Segmenter(AudioChannelKind.Loopback),
                provider,
                new TranscriptionOptions { Join = join, RetryDelay = TimeSpan.FromMilliseconds(20) },
                Store);
            Running = Pipeline.RunAsync(_stop.Token);
        }

        public TranscriptStore Store { get; } = new();
        public ChannelPipeline Pipeline { get; }
        public Task Running { get; }
        public List<string> Texts => [.. Store.All().Select(s => s.Text)];

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try { await Running; } catch (InvalidOperationException) { /* a source told to fail */ }
            _stop.Dispose();
        }
    }

    /// <summary>Three lines close together, a pause, then a fourth.</summary>
    private static readonly Said[] ThreeAndOne = [new(1, 0), new(2, 2.8), new(3, 5.6), new(4, 14)];

    [Fact]
    public async Task Lines_said_together_go_in_one_request_and_a_pause_ends_it()
    {
        var provider = new SimulatedProvider();
        await using var run = new Run(provider, new JoinOptions(), After.Ends, ThreeAndOne);
        await run.Running.WaitAsync(Patience);

        Assert.Equal(["line 1. line 2. line 3.", "line 4."], run.Texts);
        Assert.Equal(2, run.Pipeline.RequestsSent);
        Assert.Equal(4, run.Pipeline.SegmentsTranscribed);

        // One entry covers the time of all its lines, so an Ask's window still finds it.
        var joined = run.Store.All()[0];
        Assert.InRange(joined.Start.TotalSeconds, 0, 0.3);
        Assert.InRange(joined.End.TotalSeconds, 7.5, 8.2);
    }

    [Fact]
    public async Task A_held_line_is_sent_when_no_other_follows_and_does_not_count_as_waiting()
    {
        var provider = new SimulatedProvider();
        await using var run = new Run(
            provider, new JoinOptions { Hold = TimeSpan.FromMilliseconds(400) }, After.StaysOpen, new Said(1, 0));

        await Until(() => run.Pipeline.SegmentsSeen == 1);
        Assert.Equal(0, run.Pipeline.Backlog.Count);
        Assert.Equal(1, run.Pipeline.Unfinished);

        await Until(() => run.Texts.Count == 1, "the held line was sent");
        Assert.Equal(0, run.Pipeline.Unfinished);
    }

    [Fact]
    public async Task A_flush_sends_what_is_held_at_once()
    {
        // The Ask path. Holding a line for ten seconds must never cost an Ask that line.
        var provider = new SimulatedProvider();
        await using var run = new Run(provider, new JoinOptions(), After.StaysOpen, new Said(1, 0), new Said(2, 2.8));
        await Until(() => run.Pipeline.SegmentsSeen == 2);

        Assert.True(await run.Pipeline.FlushAndDrainAsync(TimeSpan.FromSeconds(3), default));
        Assert.Equal(["line 1. line 2."], run.Texts);
    }

    [Fact]
    public async Task Lines_that_fail_are_sent_again_and_none_is_lost()
    {
        // They were counted as silence and dropped: a minute without network was a minute missing.
        var failures = 3;
        var provider = new SimulatedProvider { Fails = _ => Interlocked.Decrement(ref failures) >= 0 ? Outage() : null };
        await using var run = new Run(provider, new JoinOptions(), After.Ends, ThreeAndOne);
        await run.Running.WaitAsync(Patience);

        Assert.Equal([1, 2, 3, 4], LinesIn(string.Join(" ", run.Texts)));
        Assert.Equal(0, run.Pipeline.SegmentsLost);
        Assert.Equal(0, run.Pipeline.SegmentsEmpty);
    }

    [Fact]
    public async Task One_refused_line_does_not_take_its_neighbours_with_it()
    {
        var provider = new SimulatedProvider { Fails = lines => lines.Contains(2) ? Refusal() : null };
        await using var run = new Run(provider, new JoinOptions(), After.Ends, ThreeAndOne);
        await run.Running.WaitAsync(Patience);

        Assert.Equal([1, 3, 4], LinesIn(string.Join(" ", run.Texts)));
        Assert.Equal(1, run.Pipeline.SegmentsLost);
        Assert.Equal(0, run.Pipeline.SegmentsEmpty);
    }

    [Fact]
    public async Task A_backlog_is_sent_newest_first_and_joined()
    {
        var gate = new TaskCompletionSource();
        var provider = new SimulatedProvider { Hold = gate.Task };
        var lines = Enumerable.Range(1, 40).Select(n => new Said(n, (n - 1) * 10)).ToArray();
        await using var run = new Run(provider, new JoinOptions(), After.StaysOpen, lines);

        // Four requests are out and unanswered; the rest wait behind them.
        await Until(() => run.Pipeline.SegmentsSeen == 40);
        var out0 = provider.Requests.Count;
        Assert.Equal(4, out0);

        await run.Pipeline.FlushAndDrainAsync(TimeSpan.FromMilliseconds(50), default);
        gate.SetResult();
        await Until(() => run.Texts.Count == 40);

        Assert.Equal([40], provider.Requests[out0]);
    }

    [Fact]
    public async Task An_Ask_waits_for_what_was_just_said_and_not_for_an_old_backlog()
    {
        // Line 1 is stuck at the provider; the Ask is about the last minute, four minutes later.
        var stuck = new TaskCompletionSource();
        var provider = new StuckOn(1, stuck.Task);
        var store = new TranscriptStore();
        using var stop = new CancellationTokenSource();
        var pipeline = new ChannelPipeline(
            new SpeakingSource(AudioChannelKind.Mic, [new(1, 0), new(2, 240)]),
            new Segmenter(AudioChannelKind.Mic), provider, new TranscriptionOptions(), store);
        var running = pipeline.RunAsync(stop.Token);
        await Until(() => pipeline.SegmentsSeen == 2);

        Assert.True(await pipeline.FlushAndDrainAsync(TimeSpan.FromSeconds(3), default, recent: TimeSpan.FromSeconds(60)));
        Assert.Equal("line 2.", Assert.Single(store.All()).Text);
        Assert.False(await pipeline.FlushAndDrainAsync(TimeSpan.FromMilliseconds(50), default));

        stuck.SetResult();
        await stop.CancelAsync();
        await running;
    }

    [Fact]
    public async Task What_was_heard_before_a_device_failed_is_still_transcribed()
    {
        // The failure ended the run without waiting, and the lines were left to nobody.
        var gate = new TaskCompletionSource();
        var provider = new SimulatedProvider { Hold = gate.Task };
        await using var run = new Run(provider, new JoinOptions(), After.Fails, new Said(1, 0));

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.Running.WaitAsync(Patience));
        gate.SetResult();
        await run.Pipeline.Completion.WaitAsync(Patience);

        Assert.Equal(["line 1."], run.Texts);
    }

    private sealed class StuckOn(int line, Task until) : ITranscriber
    {
        public string Name => "stuck";
        public event Action<bool>? AttemptCompleted;

        public async Task<TranscriptionResult?> TranscribeAsync(
            AudioSegment segment, TranscriptionOptions options, CancellationToken ct)
        {
            var heard = SpeakingSource.Hear(segment.Pcm);
            if (heard.Contains(line)) await until.WaitAsync(ct);
            AttemptCompleted?.Invoke(true);
            return new TranscriptionResult(string.Join(" ", heard.Select(n => $"line {n}.")), null, 1);
        }
    }
}

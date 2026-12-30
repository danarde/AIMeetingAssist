using MeetingAssist.Core.Assistant;
using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Profiles;
using MeetingAssist.Core.Session;
using MeetingAssist.Core.Transcription;
using static MeetingAssist.Tests.Doubles;

namespace MeetingAssist.Tests;

/// <summary>
/// The main feature over a long meeting: an Ask must be about what was just said. On 2026-10-08 a
/// real one answered about a topic twenty minutes old, with every test passing. Each part had
/// been tested alone with a provider that answers at once, and the Ask tests put finished lines
/// straight into the transcript, so nothing ever checked what reaches the model when people talk
/// faster than the provider allows requests.
///
/// This runs the whole path, audio to prompt, sixty times faster than life. The provider is
/// simulated, with a real one's delay and its cap on requests per minute, so it needs no key.
/// </summary>
public class LongMeetingTests
{
    /// <summary>Meeting seconds per real second.</summary>
    private const double Speed = 60;

    /// <summary>
    /// Lower than the number of lines said per minute, as Groq's free plan was, and as Google's
    /// free tier is in a lively meeting.
    /// </summary>
    private const int RequestsPerMinute = 20;

    private const int Minutes = 8;

    internal sealed record Heard(double At, List<int> Prompt);

    internal sealed record Outcome(
        IReadOnlyList<Said> Lines, List<Heard> Asks, List<int> Transcript, int Requests, int Lost)
    {
        /// <summary>
        /// Of what was said in the 45 seconds before each Ask, how much the model was sent. Short
        /// of the Ask's 60 so that a line cut in half by its edge does not count.
        /// </summary>
        public IEnumerable<double> Coverage => Asks.Select(ask =>
        {
            var recent = Lines.Where(l => l.End <= ask.At && l.Start >= ask.At - 45).Select(l => l.Number).ToList();
            return recent.Count(ask.Prompt.Contains) / (double)recent.Count;
        });
    }

    [Fact]
    public async Task Every_Ask_in_a_long_meeting_is_sent_everything_just_said()
    {
        var meeting = await HoldAsync(new JoinOptions { Hold = Real(10) });

        Assert.All(meeting.Coverage, share => Assert.Equal(1.0, share));
        Assert.True(meeting.Asks.Count >= 10, "the meeting was too short to prove anything");

        // Nothing is dropped or said twice, and the cap was never the limit.
        Assert.Equal(meeting.Lines.Select(l => l.Number), meeting.Transcript.Distinct().Order());
        Assert.Equal(0, meeting.Lost);
        Assert.True(meeting.Requests < meeting.Lines.Count / 2.0,
            $"{meeting.Requests} requests for {meeting.Lines.Count} lines");
    }

    internal static TimeSpan Real(double meetingSeconds) => TimeSpan.FromSeconds(meetingSeconds / Speed);

    /// <summary>Holds the meeting with an Ask every 30 seconds of it.</summary>
    internal static async Task<Outcome> HoldAsync(JoinOptions join)
    {
        var (mic, loopback) = Conversation();
        var lines = mic.Concat(loopback).OrderBy(l => l.Number).ToList();
        var sources = new Dictionary<AudioChannelKind, SpeakingSource>
        {
            [AudioChannelKind.Mic] = new(AudioChannelKind.Mic, mic, Speed),
            [AudioChannelKind.Loopback] = new(AudioChannelKind.Loopback, loopback, Speed)
        };

        var provider = new SimulatedProvider(Real(0.8), new RateLimiter(RequestsPerMinute, Real(60)));
        var model = new ScriptedModel("test-model", new Turn(["- notes"]));

        using var session = new MeetingSession(
            ContextProfile.Sample(), provider, new CueAssistant(new ResilientAnswerModel(model)),
            new TranscriptionOptions { Join = join, RetryDelay = Real(1) },
            new SegmenterOptions(),
            (channel, _) => sources[channel])
        {
            // Three seconds, as in the app, but not less than a loaded build machine needs.
            FlushTimeout = TimeSpan.FromMilliseconds(250),
            LagThreshold = Real(10)
        };

        session.Start();
        var asks = new List<Heard>();
        double Now() => sources.Values.Min(s => s.Position);

        for (var next = 60.0; next < Minutes * 60; next += 30)
        {
            while (Now() < next) await Task.Delay(5);
            var at = Now();
            Assert.Contains("- notes", await Collect(session.AskAsync(TimeSpan.FromSeconds(60), default)));

            // What the model is told is the most recent, not the history before it: being
            // somewhere in the history is how an old topic got answered.
            var prompt = model.Prompts[^1];
            asks.Add(new Heard(at, LinesIn(prompt[prompt.IndexOf("--- most recent ---", StringComparison.Ordinal)..])));
        }

        // To the last word, so that a missing line is the app's doing.
        foreach (var source in sources.Values) await Until(() => source.Finished, "the end of the conversation");
        await session.StopAsync();
        return new Outcome(
            lines, asks,
            [.. session.Transcript.All().SelectMany(s => LinesIn(s.Text))],
            provider.Requests.Count, session.LinesLost);
    }

    /// <summary>Two people taking turns of four sentences: 23 lines a minute, as in the real meeting.</summary>
    private static (List<Said> Mic, List<Said> Loopback) Conversation()
    {
        var (mic, loopback) = (new List<Said>(), new List<Said>());
        var at = 1.0;
        for (var number = 1; at < Minutes * 60 - 5; number++)
        {
            (((number - 1) / 4) % 2 == 0 ? loopback : mic).Add(new Said(number, at, 2.1));
            at += 2.6;
        }
        return (mic, loopback);
    }
}

/// <summary>A class of its own only so that both meetings are held at the same time.</summary>
public class LongMeetingControlTests
{
    [Fact]
    public async Task One_request_per_line_fails_the_same_meeting()
    {
        // The proof that the test above can fail: this is how the app worked when it did.
        var meeting = await LongMeetingTests.HoldAsync(JoinOptions.None);

        Assert.True(meeting.Coverage.Min() < 0.9,
            $"the lowest coverage was {meeting.Coverage.Min():P0}; the simulated provider is too generous to catch the bug");
    }
}

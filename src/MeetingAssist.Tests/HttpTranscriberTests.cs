using System.Diagnostics;
using System.Net;
using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Transcription;

namespace MeetingAssist.Tests;

/// <summary>
/// What every transcriber does when the provider is unhelpful, seen through the one in use. The distinction that matters most
/// here is between "nobody spoke" and "nobody answered": both produce no text, and confusing
/// them is what FR-7.6 exists to prevent — a green dot over an empty transcript looks exactly
/// like a quiet room. Until 2026-12-30 both came back as null, and this file asserted it: a failed
/// line was dropped from the transcript and counted as silence.
/// </summary>
public class HttpTranscriberTests
{
    private static AudioSegment Segment() =>
        new(Guid.NewGuid(), AudioChannelKind.Loopback, TimeSpan.Zero, TimeSpan.FromSeconds(2),
            Synth.Tone(TimeSpan.FromSeconds(2)), SegmentCutReason.Silence);

    private static (GeminiTranscriber Transcriber, ScriptedHandler Handler, List<bool> Health) Build(
        params HttpResponseMessage[] responses)
    {
        var handler = new ScriptedHandler(responses);
        var transcriber = new GeminiTranscriber("test-key", new HttpClient(handler), new RateLimiter(1000));
        var health = new List<bool>();
        transcriber.AttemptCompleted += health.Add;
        return (transcriber, handler, health);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static string Heard(string text) =>
        $$$"""{"candidates":[{"content":{"parts":[{"text":"{{{text}}}"}]}}]}""";

    [Fact]
    public async Task Silence_is_reported_healthy_rather_than_as_a_failure()
    {
        // Two seconds of nobody talking is a correct answer, not an outage. The whole health
        // indicator rests on this: ResilienceTests assumes it, and nothing else proves it.
        var (transcriber, _, health) = Build(Json(HttpStatusCode.OK, """{"candidates":[{"finishReason":"STOP"}]}"""));
        using var _t = transcriber;

        var result = await transcriber.TranscribeAsync(Segment(), new TranscriptionOptions(), default);

        Assert.Null(result);
        Assert.Equal([true], health);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "no", false)]
    [InlineData(HttpStatusCode.Forbidden, "no", false)]
    [InlineData(HttpStatusCode.NotFound, "models/gemini-x is not found", false)]
    [InlineData(HttpStatusCode.BadRequest, "API key not valid. Please pass a valid API key.", false)]
    [InlineData(HttpStatusCode.BadRequest, "Request contains an invalid argument.", true)]
    public async Task A_refusal_is_an_error_and_only_bad_audio_is_for_good(HttpStatusCode status, string body, bool permanent)
    {
        // Not retried in place either: the same request would be refused again.
        var (transcriber, handler, health) = Build(Json(status, body));
        using var _t = transcriber;

        var error = await Assert.ThrowsAsync<TranscriptionException>(
            () => transcriber.TranscribeAsync(Segment(), new TranscriptionOptions(), default));

        Assert.Equal(permanent, error.IsPermanent);
        Assert.Equal([false], health);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task A_provider_that_keeps_failing_is_an_error_not_silence()
    {
        var (transcriber, handler, health) = Build(
            Json(HttpStatusCode.ServiceUnavailable, "overloaded"),
            Json(HttpStatusCode.ServiceUnavailable, "overloaded"));
        using var _t = transcriber;

        var error = await Assert.ThrowsAsync<TranscriptionException>(
            () => transcriber.TranscribeAsync(Segment(), new TranscriptionOptions(), default));

        Assert.False(error.IsPermanent);
        Assert.Equal([false], health);
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task A_request_that_hangs_is_given_up_on()
    {
        using var transcriber = new GeminiTranscriber("test-key", new HttpClient(new HangingHandler()));
        var options = new TranscriptionOptions { Timeout = TimeSpan.FromMilliseconds(100), MaxAttempts = 1 };

        var error = await Assert.ThrowsAsync<TranscriptionException>(
            () => transcriber.TranscribeAsync(Segment(), options, default).WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.False(error.IsPermanent);
    }

    [Theory]
    [InlineData("Please retry in 0.05s.")]
    [InlineData("Rate limit reached. Please try again in 0.05s")]
    public async Task A_429_is_retried_using_the_delay_the_server_names(string message)
    {
        // Google states the wait only in the error body, as prose. The parser is a regex over
        // someone else's wording, the same fragility as the assistant's error matching.
        var (transcriber, handler, health) = Build(
            Json(HttpStatusCode.TooManyRequests, $$$"""{"error":{"message":"{{{message}}}"}}"""),
            Json(HttpStatusCode.OK, Heard("the customer asked about pricing")));
        using var _t = transcriber;

        var started = Stopwatch.GetTimestamp();
        var result = await transcriber.TranscribeAsync(Segment(), new TranscriptionOptions(), default);

        Assert.Equal("the customer asked about pricing", result?.Text);
        Assert.Equal(2, handler.Requests);
        Assert.Equal([true], health);

        // Less than the 200 ms and more it would wait on its own.
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 30, 190);
    }

    [Fact]
    public async Task Waiting_for_a_rate_limit_slot_does_not_count_against_the_request_timeout()
    {
        // In a busy two-sided meeting the pacer can hold a segment longer than the request
        // timeout. That wait must not expire the attempt: it used to, so the request was never
        // sent, the slot and the attempt were both spent, and the retry queued again.
        var handler = new ScriptedHandler([
            Json(HttpStatusCode.OK, Heard("first")),
            Json(HttpStatusCode.OK, Heard("second"))
        ]);
        using var transcriber = new GeminiTranscriber(
            "test-key", new HttpClient(handler), new RateLimiter(1, TimeSpan.FromMilliseconds(500)));
        var options = new TranscriptionOptions { Timeout = TimeSpan.FromMilliseconds(150) };

        await transcriber.TranscribeAsync(Segment(), options, default);
        var paced = await transcriber.TranscribeAsync(Segment(), options, default);

        Assert.NotNull(paced);
        Assert.Equal("second", paced.Text);
        Assert.True(paced.WaitedForSlot > options.Timeout, "the test did not actually pace past the timeout");
        Assert.Equal(1, paced.Attempts);
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }
    }

    /// <summary>Hands back queued responses in order, and counts what was asked of it.</summary>
    private sealed class ScriptedHandler(HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new(responses);

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // As the real handler would: an expired attempt never reaches the server.
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            return Task.FromResult(_responses.Count > 0
                ? _responses.Dequeue()
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Heard("extra")) });
        }
    }
}

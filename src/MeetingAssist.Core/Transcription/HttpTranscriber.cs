using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using MeetingAssist.Core.Audio;
using Serilog;

namespace MeetingAssist.Core.Transcription;

/// <summary>
/// A provider that takes one piece of audio per HTTP request and answers with its text. The
/// pacing, timeout and retry rules live here once, and a provider only says how to build its
/// request and read its answer.
/// </summary>
public abstract partial class HttpTranscriber : ITranscriber, IDisposable
{
    private readonly bool _ownsHttp;

    protected HttpTranscriber(string apiKey, string keyName, HttpClient? http, RateLimiter limiter)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException($"The API key is empty: {keyName}.", nameof(apiKey));

        _ownsHttp = http is null;
        Http = http ?? new HttpClient();

        // One limiter per transcriber instance, and both channel pipelines share the instance,
        // so the budget is enforced across the whole session rather than per channel.
        Limiter = limiter;
    }

    /// <summary>Subclasses set their key header here: in a header only, never a URL (spec FR-10.4).</summary>
    protected HttpClient Http { get; }

    /// <summary>Shared across every channel using this transcriber.</summary>
    public RateLimiter Limiter { get; }

    public abstract string Name { get; }

    protected abstract string Endpoint(TranscriptionOptions options);

    /// <summary>The request body, built anew for each attempt: a sent one cannot be sent again.</summary>
    protected abstract HttpContent BuildContent(byte[] wav, TranscriptionOptions options);

    /// <summary>The transcript in the provider's answer; empty when it heard no words.</summary>
    protected virtual string ReadText(System.Text.Json.JsonElement root) =>
        root.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";

    /// <summary>The audio length the provider reports, when it reports one.</summary>
    protected virtual double? ReadDuration(System.Text.Json.JsonElement root) =>
        root.TryGetProperty("duration", out var d) && d.TryGetDouble(out var seconds) ? seconds : null;

    public event Action<bool>? AttemptCompleted;

    public async Task<TranscriptionResult?> TranscribeAsync(
        AudioSegment segment, TranscriptionOptions options, CancellationToken ct)
    {
        var wav = WavIo.WrapPcm(segment.Pcm);
        var pacedFor = TimeSpan.Zero;

        for (var attempt = 1; attempt <= options.MaxAttempts; attempt++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            try
            {
                // Claim a slot before spending the round trip. Retries pass through here too,
                // since a retry is just as chargeable as a first attempt.
                var waited = await Limiter.AcquireAsync(ct).ConfigureAwait(false);
                pacedFor += waited;
                if (waited > TimeSpan.FromMilliseconds(250))
                {
                    Log.Debug("Paced segment {Id}: waited {WaitedMs:F0}ms for a rate-limit slot",
                        segment.Id.ToString()[..8], waited.TotalMilliseconds);
                }

                // The timeout covers the request, not the queue. Started before the wait, a
                // segment paced for longer than it timed out before it was ever sent — and
                // still spent the slot and the attempt, which under sustained load fed the
                // backlog that caused it.
                cts.CancelAfter(options.Timeout);

                using var content = BuildContent(wav, options);
                using var response = await Http.PostAsync(Endpoint(options), content, cts.Token).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    if (!IsRetryable(response.StatusCode) || attempt == options.MaxAttempts)
                    {
                        Log.Warning("{Provider} {Status} for segment {Id}: {Body}",
                            Name, (int)response.StatusCode, segment.Id.ToString()[..8], Truncate(body, 300));
                        AttemptCompleted?.Invoke(false);
                        throw new TranscriptionException(
                            $"{Name} answered {(int)response.StatusCode}", IsPermanent(response.StatusCode, body));
                    }

                    // A 429 means the pacer's model of the budget is behind the server's —
                    // clock skew, or another process sharing the key. The server states how
                    // long to wait; guessing shorter just burns another request.
                    var hint = RetryAfter(response, body);
                    if (hint is not null)
                    {
                        Log.Debug("{Provider} {Status} for segment {Id}; honouring retry-after {DelayMs:F0}ms",
                            Name, (int)response.StatusCode, segment.Id.ToString()[..8], hint.Value.TotalMilliseconds);
                        await Task.Delay(Cap(hint.Value), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await BackoffAsync(attempt, ct).ConfigureAwait(false);
                    }
                    continue;
                }

                using var doc = System.Text.Json.JsonDocument.Parse(body);
                var text = ReadText(doc.RootElement).Trim();
                var duration = ReadDuration(doc.RootElement);

                // Reported healthy even when the text is empty: the provider answered, and a
                // silent two seconds is a correct answer rather than a failure.
                AttemptCompleted?.Invoke(true);

                return text.Length == 0 ? null : new TranscriptionResult(text, duration, attempt, pacedFor);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TranscriptionException)
            {
                throw;
            }
            catch (Exception ex) when (attempt < options.MaxAttempts)
            {
                Log.Debug(ex, "{Provider} attempt {Attempt} failed for segment {Id}",
                    Name, attempt, segment.Id.ToString()[..8]);
                await BackoffAsync(attempt, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A failing provider must not stop capture (spec FR-4.8). The caller keeps the
                // audio and sends it again later.
                Log.Warning(ex, "{Provider} gave up on segment {Id} after {Attempts} attempts",
                    Name, segment.Id.ToString()[..8], options.MaxAttempts);
                AttemptCompleted?.Invoke(false);
                throw new TranscriptionException($"{Name} did not answer", isPermanent: false, ex);
            }
        }

        AttemptCompleted?.Invoke(false);
        throw new TranscriptionException($"{Name} was not asked: MaxAttempts is {options.MaxAttempts}", isPermanent: false);
    }

    /// <summary>
    /// The audio itself is at fault, so sending it again cannot help. A key, model or quota problem
    /// says nothing about the audio, which is kept. Google answers a wrong key with a 400, the
    /// same code as bad audio, so that one is told apart by its wording.
    /// </summary>
    private static bool IsPermanent(HttpStatusCode code, string body) =>
        (int)code is 400 or 413 or 415 or 422
        && !body.Contains("API_KEY", StringComparison.OrdinalIgnoreCase)
        && !body.Contains("API key", StringComparison.OrdinalIgnoreCase);

    private static bool IsRetryable(HttpStatusCode code) =>
        code == HttpStatusCode.TooManyRequests || (int)code >= 500;

    /// <summary>
    /// How long the server asked us to wait. A <c>retry-after</c> header first; Google states the
    /// delay in the error body instead ("Please retry in 34.07s"), and others write "try again
    /// in 3s", so the body is read when there is no header.
    /// </summary>
    private static TimeSpan? RetryAfter(HttpResponseMessage response, string body)
    {
        if (response.Headers.RetryAfter is { } header)
        {
            if (header.Delta is { } delta && delta > TimeSpan.Zero) return delta;
            if (header.Date is { } date)
            {
                var until = date - DateTimeOffset.UtcNow;
                if (until > TimeSpan.Zero) return until;
            }
        }

        var match = RetryHint().Match(body);
        if (!match.Success) return null;

        var seconds = 0d;
        if (match.Groups["m"].Success) seconds += double.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) * 60;
        if (match.Groups["s"].Success) seconds += double.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture);
        return seconds > 0 ? TimeSpan.FromSeconds(seconds) : null;
    }

    /// <summary>Matches "retry in 34.07s", "try again in 3s", "try again in 1m30s".</summary>
    [GeneratedRegex(@"(?:re)?try(?: again)? in\s*(?:(?<m>[\d.]+)m)?(?:(?<s>[\d.]+)s)?", RegexOptions.IgnoreCase)]
    private static partial Regex RetryHint();

    /// <summary>
    /// A server can name a delay far longer than it is worth holding a place for: hours, when a
    /// daily quota is used up. Past this the request gives its place back; its audio is kept.
    /// </summary>
    private static TimeSpan Cap(TimeSpan delay) =>
        delay > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : delay;

    private static Task BackoffAsync(int attempt, CancellationToken ct)
    {
        var baseMs = 200 * Math.Pow(2, attempt - 1);
        var jitter = Random.Shared.Next(0, 120);
        return Task.Delay(TimeSpan.FromMilliseconds(baseMs + jitter), ct);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";

    public void Dispose()
    {
        // An injected HttpClient belongs to the caller.
        if (_ownsHttp) Http.Dispose();
        GC.SuppressFinalize(this);
    }
}

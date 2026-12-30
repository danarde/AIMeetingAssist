using MeetingAssist.Core.Audio;

namespace MeetingAssist.Core.Transcription;

/// <summary>A transcribed utterance, attributed to a channel and placed on the session timeline.</summary>
public sealed record TranscriptSegment(
    Guid Id,
    AudioChannelKind Channel,
    TimeSpan Start,
    TimeSpan End,
    string Text,
    SegmentCutReason CutReason)
{
    public TimeSpan Duration => End - Start;
}

public sealed class TranscriptionOptions
{
    public string ModelId { get; set; } = GeminiTranscriber.DefaultModel;

    /// <summary>ISO-639-1, always sent explicitly (spec FR-4.4). Auto-detect is unreliable on short chunks.</summary>
    public string Language { get; set; } = "en";

    /// <summary>Static vocabulary priming (spec D9/D10). Never prior transcript.</summary>
    public string Vocabulary { get; set; } = "";

    /// <summary>One request's limit. The slowest answer measured was 1.3 s, so this is a hang.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Attempts in a row. After these the audio goes back in the queue; it is not lost.</summary>
    public int MaxAttempts { get; set; } = 2;

    /// <summary>
    /// The pause after a failure before sending again; it doubles, up to thirty seconds, for as
    /// long as the provider keeps failing.
    /// </summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How lines are joined into requests.</summary>
    public JoinOptions Join { get; set; } = JoinOptions.None;
}

/// <summary>
/// When lines are sent, and how many go together. A meeting is a stream of short lines, about
/// 1,200 an hour, and one request each is what outran a provider's limit and left the transcript
/// twenty minutes behind (backlog §5). Joining costs an Ask nothing: it sends what is held at once.
/// </summary>
public sealed record JoinOptions
{
    /// <summary>
    /// Lines join only when the same side carried on within this. Measured on a real meeting: a
    /// longer gap usually means the other side spoke, and joining across that puts their line out
    /// of order (76 lines of 973 at this gap, 371 with no limit).
    /// </summary>
    public TimeSpan Gap { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Speech to collect before sending without being asked to.</summary>
    public TimeSpan Span { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Longest wait for the next line; a line takes at most eight seconds to be said.</summary>
    public TimeSpan Hold { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How much may go in one request when lines are waiting, so a backlog clears fast.</summary>
    public TimeSpan CatchUpSpan { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>One request per line, at once: for a provider with no such limit, and for tests.</summary>
    public static JoinOptions None { get; } = new()
    {
        Gap = TimeSpan.Zero, Span = TimeSpan.Zero, Hold = TimeSpan.Zero, CatchUpSpan = TimeSpan.Zero
    };
}

/// <summary>
/// The provider did not transcribe the audio: unreachable, over its limit, or refusing it. Never
/// thrown for silence. Until these were told apart, audio that failed was counted as a quiet
/// moment and dropped without a word to the user.
/// </summary>
public sealed class TranscriptionException(string message, bool isPermanent, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>The same audio would be refused again, so it is not worth keeping.</summary>
    public bool IsPermanent { get; } = isPermanent;
}

/// <summary>
/// Transcribes one audio segment. Deliberately minimal — the concurrency, ordering and event
/// surface live in the channel pipeline so that a genuinely streaming provider
/// (Deepgram, AssemblyAI) can replace the pipeline without every provider carrying that
/// machinery. Spec D6 keeps that swap open; this is the shape it settled into.
/// </summary>
public interface ITranscriber
{
    string Name { get; }

    /// <summary>
    /// Returns the text, or null when the provider answered that nothing was said.
    /// </summary>
    /// <exception cref="TranscriptionException">The provider did not transcribe it.</exception>
    Task<TranscriptionResult?> TranscribeAsync(AudioSegment segment, TranscriptionOptions options, CancellationToken ct);

    /// <summary>
    /// Raised once per segment: <c>true</c> when the provider answered — with text, or with a
    /// confirmed nothing — and <c>false</c> when it could not be reached or refused after every
    /// retry.
    ///
    /// It is what the overlay's indicator rests on: without it a total outage looks exactly like
    /// a quiet room, the misleading state FR-7.6 exists to prevent.
    /// </summary>
    event Action<bool>? AttemptCompleted;
}

/// <summary>
/// <paramref name="WaitedForSlot"/> is time spent queued behind the provider's rate limit
/// rather than waiting on the provider. It is reported separately so it can be subtracted from
/// the measured STT latency — otherwise a paced run makes transcription look 60s slow when the
/// request itself took 300ms.
/// </summary>
public sealed record TranscriptionResult(
    string Text, double? AudioSeconds, int Attempts, TimeSpan WaitedForSlot = default);

using System.Diagnostics;
using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Diagnostics;
using MeetingAssist.Core.Transcription;
using Serilog;

namespace MeetingAssist.Core.Session;

/// <summary>
/// One channel end to end: source -> segmenter -> transcriber -> store, with timing recorded at
/// every hop. Owns the concurrency, the joining and the retrying, so <see cref="ITranscriber"/>
/// implementations stay trivial and every provider behaves the same.
///
/// A line is held for a moment to be joined with the next (<see cref="JoinOptions"/>), then sent.
/// An Ask sends what is held at once. When lines wait, the newest are sent first and as many as
/// fit go together, so what an Ask is about stays current and a backlog clears in a few requests.
/// A line the provider could not take is kept and sent again; it leaves the queue only when it is
/// transcribed, found to be silence, or refused for good.
/// </summary>
public sealed class ChannelPipeline(
    IAudioSource source,
    Segmenter segmenter,
    ITranscriber transcriber,
    TranscriptionOptions options,
    TranscriptStore store,
    int maxConcurrentRequests = 4)
{
    /// <summary>One line heard and not yet dealt with.</summary>
    private sealed class Line(AudioSegment audio, int number)
    {
        public AudioSegment Audio => audio;

        /// <summary>Its place in the order spoken; lines join only with their neighbours.</summary>
        public int Number => number;

        public long Heard { get; } = Stopwatch.GetTimestamp();

        /// <summary>When it was let go to be sent, or null while it is held for joining.</summary>
        public long? Released { get; set; }

        public bool Sending { get; set; }

        /// <summary>Was in a joined request that was refused, so it is tried by itself.</summary>
        public bool Alone { get; set; }
    }

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly JoinOptions _join = options.Join;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _wake = new(0);

    /// <summary>Every line not yet dealt with, in the order spoken. Guarded by <see cref="_gate"/>.</summary>
    private readonly List<Line> _lines = [];
    private int _requests;
    private int _taken;

    /// <summary>When the newest line heard so far ended.</summary>
    private TimeSpan _lastEnd;

    /// <summary>Lines up to this number are wanted now, however short.</summary>
    private int _releaseThrough;
    private bool _closed;
    private TimeSpan _retryDelay;
    private long _notBefore;

    /// <summary>The loudest frame since the last <see cref="TakePeak"/>, as float bits.</summary>
    private int _peakBits;

    public AudioChannelKind Channel => source.Channel;
    public int SegmentsSeen { get; private set; }
    public int SegmentsTranscribed { get; private set; }

    /// <summary>Lines the provider answered were silence. Failures are never counted here.</summary>
    public int SegmentsEmpty { get; private set; }

    /// <summary>Lines the provider refused for good: missing from the transcript.</summary>
    public int SegmentsLost { get; private set; }

    /// <summary>Requests sent, which joining keeps well below the number of lines.</summary>
    public int RequestsSent { get; private set; }

    public double AudioSecondsSent { get; private set; }

    /// <summary>
    /// The transcribing half of <see cref="RunAsync(CancellationToken, CancellationToken)"/>. It
    /// outlives a capture device that fails: what was heard before it did is still transcribed.
    /// </summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// What is waiting to be transcribed: how many lines, and how long the longest has waited.
    /// Lines held for joining are not waiting; an Ask would send them at once.
    /// </summary>
    public (int Count, TimeSpan OldestAge) Backlog
    {
        get
        {
            var now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                var waiting = _lines.Where(l => l.Released is not null).ToList();
                return (waiting.Count, waiting.Count == 0
                    ? TimeSpan.Zero
                    : waiting.Max(l => Stopwatch.GetElapsedTime(l.Released!.Value, now)));
            }
        }
    }

    /// <summary>Every line heard and not dealt with, held ones included: what a stop would lose.</summary>
    public int Unfinished
    {
        get { lock (_gate) return _lines.Count; }
    }

    /// <summary>Runs until the source is exhausted or cancelled; cancelling abandons the backlog too.</summary>
    public Task RunAsync(CancellationToken ct) => RunAsync(ct, ct);

    /// <summary>
    /// Runs until the source is exhausted or <paramref name="capture"/> is cancelled, then
    /// transcribes what is left. Only <paramref name="transcription"/> abandons that: stopping
    /// to listen must not throw away what was already heard.
    /// </summary>
    public async Task RunAsync(CancellationToken capture, CancellationToken transcription)
    {
        Completion = TranscribeAllAsync(transcription);

        try
        {
            await foreach (var frame in source.ReadAsync(capture).ConfigureAwait(false))
            {
                RecordLevel(frame);
                segmenter.Push(frame);
            }
        }
        catch (OperationCanceledException) { /* expected on stop */ }
        finally
        {
            segmenter.Complete();
        }

        await Completion.ConfigureAwait(false);
    }

    /// <summary>
    /// The loudest sound (RMS, 0–1) heard since the last call, then reset: what the overlay's
    /// level meter shows, so the user can see audio arriving on each channel.
    /// </summary>
    public float TakePeak() => BitConverter.Int32BitsToSingle(Interlocked.Exchange(ref _peakBits, 0));

    private void RecordLevel(AudioFrame frame)
    {
        var rms = frame.WasapiSilent ? 0f : (float)EnergyVad.Rms(frame.Pcm);
        int seen;
        do
        {
            seen = Volatile.Read(ref _peakBits);
            if (rms <= BitConverter.Int32BitsToSingle(seen)) return;
        }
        while (Interlocked.CompareExchange(ref _peakBits, BitConverter.SingleToInt32Bits(rms), seen) != seen);
    }

    private Task TranscribeAllAsync(CancellationToken ct) => Task.WhenAll(TakeLinesAsync(ct), SendLinesAsync(ct));

    private async Task TakeLinesAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var segment in segmenter.Segments.ReadAllAsync(ct).ConfigureAwait(false))
            {
                SegmentsSeen++;
                lock (_gate)
                {
                    _lines.Add(new Line(segment, ++_taken));
                    _lastEnd = segment.End;
                }
                _wake.Release();
            }
        }
        catch (OperationCanceledException) { /* abandoned */ }

        lock (_gate) _closed = true;
        _wake.Release();
    }

    /// <summary>The one place that decides what is sent next, and when.</summary>
    private async Task SendLinesAsync(CancellationToken ct)
    {
        var running = new List<Task>();
        try
        {
            while (true)
            {
                var send = new List<List<Line>>();
                TimeSpan wait;

                lock (_gate)
                {
                    var now = Stopwatch.GetTimestamp();
                    Release(now);
                    while (TakeRequest(now) is { } request) send.Add(request);
                    if (_closed && _lines.Count == 0) break;
                    wait = UntilNextChange(now);
                }

                running.RemoveAll(t => t.IsCompleted);
                running.AddRange(send.Select(request => TranscribeAsync(request, ct)));
                await _wake.WaitAsync(wait, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* abandoned */ }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    /// <summary>
    /// Lets held lines go once nothing more can usefully join them: the talk moved on, there is
    /// enough of it, the next line is not coming, or someone is waiting for it.
    /// </summary>
    private void Release(long now)
    {
        var held = _lines.Where(l => l.Released is null).ToList();
        if (held.Count == 0) return;

        var through = _closed ? int.MaxValue : _releaseThrough;

        for (var i = 1; i < held.Count; i++)
            if (!Joins(held[i - 1], held[i])) through = Math.Max(through, held[i - 1].Number);

        // The lines after the last break are the ones still open to a next.
        var open = held.Where(l => l.Number > through).ToList();
        if (open.Count > 0
            && (open[^1].Audio.End - open[0].Audio.Start >= _join.Span
                || Stopwatch.GetElapsedTime(open[^1].Heard, now) >= _join.Hold))
            through = open[^1].Number;

        foreach (var line in held)
            if (line.Number <= through) line.Released = now;
    }

    /// <summary>The next request: the newest line that is ready, and the ready lines leading up to it.</summary>
    private List<Line>? TakeRequest(long now)
    {
        if (_requests >= maxConcurrentRequests || now < _notBefore) return null;

        var last = _lines.FindLastIndex(l => l.Released is not null && !l.Sending);
        if (last < 0) return null;

        var first = last;
        while (first > 0
               && _lines[first - 1] is { Released: not null, Sending: false } before
               && Joins(before, _lines[first])
               && _lines[last].Audio.End - before.Audio.Start <= _join.CatchUpSpan)
            first--;

        var request = _lines.GetRange(first, last - first + 1);
        foreach (var line in request) line.Sending = true;
        _requests++;
        RequestsSent++;
        return request;
    }

    private bool Joins(Line before, Line after) =>
        _join.CatchUpSpan > TimeSpan.Zero
        && after.Number == before.Number + 1
        && !before.Alone && !after.Alone
        && after.Audio.Start - before.Audio.End <= _join.Gap;

    /// <summary>How long nothing will change by itself; a new line or a finished request wakes it sooner.</summary>
    private TimeSpan UntilNextChange(long now)
    {
        var next = Timeout.InfiniteTimeSpan;

        if (_lines.LastOrDefault(l => l.Released is null) is { } held)
            next = _join.Hold - Stopwatch.GetElapsedTime(held.Heard, now);

        if (now < _notBefore && _lines.Any(l => l.Released is not null && !l.Sending))
        {
            var retry = Stopwatch.GetElapsedTime(now, _notBefore);
            if (next == Timeout.InfiniteTimeSpan || retry < next) next = retry;
        }

        // A millisecond over, so the wait does not end a tick early and have to be repeated.
        return next == Timeout.InfiniteTimeSpan ? next : TimeSpan.FromMilliseconds(Math.Max(0, next.TotalMilliseconds) + 1);
    }

    private async Task TranscribeAsync(List<Line> request, CancellationToken ct)
    {
        var audio = Join(request);
        var timer = new StageTimer($"chunk.{Channel}", audio.Id.ToString("N")[..8]);

        try
        {
            var result = await transcriber.TranscribeAsync(audio, options, ct).ConfigureAwait(false);

            // Time spent queued behind the provider's rate limit is not the provider's
            // response time; recording it as such would misreport spec section 5.1.
            timer.MarkExcluding("sttResponse",
                result?.WaitedForSlot.TotalMilliseconds ?? 0, "rateLimitWait");

            // Stored before the line leaves the queue, so whoever waits for the queue to clear
            // finds the text in the transcript.
            if (result is not null)
            {
                store.Append(new TranscriptSegment(
                    audio.Id, audio.Channel, audio.Start, audio.End, result.Text, audio.CutReason));
                timer.Mark("stored");
            }

            lock (_gate)
            {
                _lines.RemoveAll(request.Contains);
                _retryDelay = TimeSpan.Zero;
                _notBefore = 0;

                if (result is null) SegmentsEmpty += request.Count;
                else
                {
                    SegmentsTranscribed += request.Count;
                    AudioSecondsSent += result.AudioSeconds ?? AudioFormat.DurationOf(audio.Pcm.Length).TotalSeconds;
                }
            }

            Log.Debug("{Timing} lines={Lines} cut={Cut} dur={Dur:F1}s attempts={Attempts} empty={Empty}",
                timer.Format(), request.Count, audio.CutReason, audio.Duration.TotalSeconds, result?.Attempts, result is null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* abandoned */ }
        catch (Exception ex)
        {
            KeepOrDrop(request, ex);
        }
        finally
        {
            lock (_gate)
            {
                _requests--;
                foreach (var line in request) line.Sending = false;
            }
            _wake.Release();
        }
    }

    /// <summary>
    /// A failure is the provider's, not the audio's, until it says otherwise: the lines stay, and
    /// are sent again after a pause that grows while it keeps failing. Only a line refused on its
    /// own account is dropped, and then it is counted.
    /// </summary>
    private void KeepOrDrop(List<Line> request, Exception ex)
    {
        lock (_gate)
        {
            if (ex is TranscriptionException { IsPermanent: true })
            {
                if (request.Count > 1)
                {
                    foreach (var line in request) line.Alone = true;
                    Log.Warning("{Channel}: {Lines} joined lines were refused; trying each by itself", Channel, request.Count);
                    return;
                }

                _lines.Remove(request[0]);
                SegmentsLost++;
                Log.Error("{Channel}: a line was refused and is missing from the transcript: {Reason}", Channel, ex.Message);
                return;
            }

            // Several requests fail together in an outage; that is one failure, not four.
            var now = Stopwatch.GetTimestamp();
            if (now < _notBefore) return;

            var doubled = _retryDelay * 2;
            _retryDelay = doubled < options.RetryDelay ? options.RetryDelay
                : doubled > MaxRetryDelay ? MaxRetryDelay
                : doubled;
            _notBefore = now + (long)(_retryDelay.TotalSeconds * Stopwatch.Frequency);

            Log.Warning("{Channel}: {Lines} line(s) not transcribed, trying again in {Delay}: {Reason}",
                Channel, request.Count, _retryDelay, ex.Message);
        }
    }

    private static AudioSegment Join(List<Line> lines)
    {
        if (lines.Count == 1) return lines[0].Audio;

        var last = lines[^1].Audio;
        return lines[0].Audio with
        {
            End = last.End,
            CutReason = last.CutReason,
            Pcm = [.. lines.SelectMany(l => l.Audio.Pcm)]
        };
    }

    /// <summary>
    /// Closes the open chunk, sends everything held, and waits for it, bounded by
    /// <paramref name="timeout"/>. This is the Ask path (spec FR-6.1): it is what keeps the
    /// sentence that just ended from being missing at exactly the moment it is needed.
    /// </summary>
    /// <param name="recent">
    /// Wait only for what was said this recently, or null for everything. An Ask is about the last
    /// minutes, so an old backlog must not use up its wait.
    /// </param>
    /// <returns>False when some of it is still not transcribed.</returns>
    public async Task<bool> FlushAndDrainAsync(TimeSpan timeout, CancellationToken ct, TimeSpan? recent = null)
    {
        segmenter.Flush();
        var through = segmenter.Emitted;
        lock (_gate)
        {
            _releaseThrough = Math.Max(_releaseThrough, through);
            // Someone is waiting: worth trying a provider that was failing a moment ago.
            _notBefore = 0;
        }
        _wake.Release();

        // A segment the reader has not taken yet is not in the queue either, so an empty queue
        // alone can read as drained just after a flush. Waiting for every emitted segment to be
        // taken closes that gap.
        bool Busy()
        {
            lock (_gate)
            {
                if (_taken < through) return true;
                var asked = _lines.Where(l => l.Number <= through).ToList();
                return asked.Count > 0
                       && (recent is not { } window || asked[^1].Audio.End >= _lastEnd - window);
            }
        }

        var started = Stopwatch.GetTimestamp();
        while (Busy() && Stopwatch.GetElapsedTime(started) < timeout)
            await Task.Delay(15, ct).ConfigureAwait(false);

        var drained = !Busy();
        if (!drained)
            Log.Warning("{Channel}: {N} line(s) still not transcribed after {Timeout}ms",
                Channel, Unfinished, timeout.TotalMilliseconds);
        return drained;
    }
}

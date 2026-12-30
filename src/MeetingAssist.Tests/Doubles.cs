using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MeetingAssist.Core.Assistant;
using MeetingAssist.Core.Audio;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Providers;
using MeetingAssist.Core.Transcription;

namespace MeetingAssist.Tests;

/// <summary>
/// Test doubles shared by every fixture that only needs a session to run without touching a
/// real device or provider. Kept here, rather than duplicated per test class, because a session
/// test does not care which file declares "yields silence forever" — it cares that every file
/// agrees on what that means.
/// </summary>
internal static class Doubles
{
    /// <summary>Yields silence forever, so a session can run without touching a device.</summary>
    internal sealed class SilentSource(AudioChannelKind channel) : IAudioSource
    {
        public AudioChannelKind Channel => channel;
        public string Description => $"{channel} (silent)";

        public async IAsyncEnumerable<AudioFrame> ReadAsync([EnumeratorCancellation] CancellationToken ct)
        {
            var at = TimeSpan.Zero;
            var frame = TimeSpan.FromMilliseconds(50);
            while (!ct.IsCancellationRequested)
            {
                yield return new AudioFrame(channel, at, new byte[AudioFormat.BytesFor(frame)], false);
                at += frame;
                await Task.Delay(5, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Produces no audio at all, so the session runs without touching a device.</summary>
    internal sealed class EmptySource(AudioChannelKind channel) : IAudioSource
    {
        public AudioChannelKind Channel => channel;
        public string Description => $"{channel} (empty)";

        public async IAsyncEnumerable<AudioFrame> ReadAsync([EnumeratorCancellation] CancellationToken ct)
        {
            while (!ct.IsCancellationRequested) await Task.Delay(20, ct).ConfigureAwait(false);
            yield break;
        }
    }

    /// <summary>Throws as soon as it is read, simulating a capture device disappearing.</summary>
    internal sealed class ExplodingSource(AudioChannelKind channel) : IAudioSource
    {
        public AudioChannelKind Channel => channel;
        public string Description => $"{channel} (throws)";

        public async IAsyncEnumerable<AudioFrame> ReadAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            throw new InvalidOperationException("device disappeared");
#pragma warning disable CS0162 // Required to make this an iterator.
            yield break;
#pragma warning restore CS0162
        }
    }

    /// <summary>Streams a fixed sequence of chunks, one per yield.</summary>
    internal sealed class StubAssistant(params string[] chunks) : IAssistant
    {
        public string Name => "stub";
        public string ModelId => "stub-1";
        public AssistUsage? LastUsage => null;

        public async IAsyncEnumerable<string> AskAsync(
            AssistRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var c in chunks)
            {
                await Task.Yield();
                yield return c;
            }
        }
    }

    /// <summary>Something said, by its number, which <see cref="SimulatedProvider"/> hears back as "line 7.".</summary>
    internal sealed record Said(int Number, double Start, double Seconds = 2.2)
    {
        public double End => Start + Seconds;
    }

    /// <summary>
    /// A channel on which the given lines are said, each at its time in the meeting. The line's
    /// number is in the audio itself (the wave's height), so a test follows real audio all the way
    /// through the segmenter, the joining and the provider rather than handing in finished text.
    /// </summary>
    /// <param name="speed">Meeting seconds per real second, or null to say everything at once.</param>
    /// <param name="then">What the device does after the last line.</param>
    internal sealed class SpeakingSource(
        AudioChannelKind channel, IReadOnlyList<Said> lines, double? speed = null, After then = After.StaysOpen) : IAudioSource
    {
        private const double Frame = 0.05;
        private const short Loud = 8000;

        public AudioChannelKind Channel => channel;
        public string Description => $"{channel} (speaking)";

        /// <summary>How far into the meeting it is.</summary>
        public double Position { get; private set; }

        /// <summary>Everything has been said.</summary>
        public bool Finished { get; private set; }

        public async IAsyncEnumerable<AudioFrame> ReadAsync([EnumeratorCancellation] CancellationToken ct)
        {
            var started = Stopwatch.GetTimestamp();
            // Long enough after the last line for it to be cut by the silence that follows.
            var end = lines.Count == 0 ? 0 : lines.Max(l => l.End) + 0.6;

            for (var i = 0; i * Frame < end; i++)
            {
                var at = i * Frame;
                while (speed is { } s && Stopwatch.GetElapsedTime(started).TotalSeconds * s < at)
                    await Task.Delay(10, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                var pcm = new byte[AudioFormat.BytesFor(TimeSpan.FromSeconds(Frame))];
                if (lines.FirstOrDefault(l => at >= l.Start && at < l.End) is { } line)
                    for (var n = 0; n < pcm.Length; n += 2)
                        BitConverter.TryWriteBytes(pcm.AsSpan(n), (short)((n / 2 % 20 < 10 ? 1 : -1) * (Loud + line.Number)));

                yield return new AudioFrame(channel, TimeSpan.FromSeconds(at), pcm);
                Position = at + Frame;
            }

            Finished = true;
            if (then == After.Fails) throw new InvalidOperationException("device disappeared");
            if (then == After.StaysOpen) await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }

        /// <summary>The numbers of the lines in a piece of audio, in the order said.</summary>
        public static List<int> Hear(byte[] pcm)
        {
            var heard = new List<int>();
            for (var n = 0; n + 1 < pcm.Length; n += 2)
            {
                var number = Math.Abs((int)BitConverter.ToInt16(pcm, n)) - Loud;
                if (number >= 0 && (heard.Count == 0 || heard[^1] != number)) heard.Add(number);
            }
            return heard;
        }
    }

    internal enum After { StaysOpen, Ends, Fails }

    /// <summary>
    /// A transcription provider with everything that makes a real one difficult, and no key: it
    /// takes time to answer, caps requests per minute, and can be told to fail. It hears the
    /// lines a <see cref="SpeakingSource"/> says.
    /// </summary>
    internal sealed class SimulatedProvider(TimeSpan? latency = null, RateLimiter? cap = null) : ITranscriber
    {
        private readonly List<int[]> _requests = [];

        public string Name => "simulated";
        public event Action<bool>? AttemptCompleted;

        /// <summary>Given the lines in a request, the failure to answer with, or null to transcribe it.</summary>
        public Func<IReadOnlyList<int>, Exception?> Fails { get; set; } = _ => null;

        /// <summary>While set, requests wait for it.</summary>
        public Task Hold { get; set; } = Task.CompletedTask;

        /// <summary>The lines in each request, in the order received, failed ones included.</summary>
        public List<int[]> Requests
        {
            get { lock (_requests) return [.. _requests]; }
        }

        public async Task<TranscriptionResult?> TranscribeAsync(
            AudioSegment segment, TranscriptionOptions options, CancellationToken ct)
        {
            var lines = SpeakingSource.Hear(segment.Pcm);
            lock (_requests) _requests.Add([.. lines]);

            if (cap is not null) await cap.AcquireAsync(ct).ConfigureAwait(false);
            await Hold.WaitAsync(ct).ConfigureAwait(false);
            if (latency is { } wait) await Task.Delay(wait, ct).ConfigureAwait(false);

            if (Fails(lines) is { } failure)
            {
                AttemptCompleted?.Invoke(false);
                throw failure;
            }

            AttemptCompleted?.Invoke(true);
            return lines.Count == 0
                ? null
                : new TranscriptionResult(string.Join(" ", lines.Select(n => $"line {n}.")), segment.Duration.TotalSeconds, 1);
        }
    }

    /// <summary>The line numbers in a text, whether a transcript or a prompt.</summary>
    internal static List<int> LinesIn(string text) =>
        [.. Regex.Matches(text, @"line (\d+)\.").Select(m => int.Parse(m.Groups[1].Value))];

    /// <summary>One answer of a <see cref="ScriptedModel"/>.</summary>
    internal sealed record Turn(string[] Chunks, Exception? Then = null, bool HangsAfter = false);

    /// <summary>A language model that does what each turn says, and keeps the prompts it was sent.</summary>
    internal sealed class ScriptedModel(string id, params Turn[] turns) : IAnswerModel
    {
        private int _next;

        public string ModelId => id;
        public AssistUsage? LastUsage => null;
        public List<string> Prompts { get; } = [];
        public string Explain(Exception error) => error.Message;

        public async IAsyncEnumerable<string> CompleteAsync(
            string system, string user, float temperature, [EnumeratorCancellation] CancellationToken ct)
        {
            Prompts.Add(user);
            var turn = turns[Math.Min(_next++, turns.Length - 1)];
            await Task.Yield();
            foreach (var chunk in turn.Chunks) yield return chunk;

            // Deliberately deaf to cancellation, as a hung connection can be.
            if (turn.HangsAfter) await Task.Delay(Timeout.Infinite, CancellationToken.None);
            if (turn.Then is not null) throw turn.Then;
        }
    }

    /// <summary>A provider that only transcribes, to prove the app does not assume one does both jobs.</summary>
    internal sealed class FakeSpeechProvider : ITranscriptionProvider
    {
        public string Id => "speechco";
        public string DisplayName => "Speech Co";
        public string KeyName => "speechCoApiKey";
        public string KeyVariable => "AI_MEETING_ASSIST_TESTS_SPEECHCO_KEY";
        public string KeysUrl => "https://example.com";
        public string DefaultTranscriptionModel => "speech-1";
        public int MaxVocabularyTerms => 10;
        public JoinOptions Join => JoinOptions.None;
        public ITranscriber CreateTranscriber(string apiKey) => new FakeTranscriber();

        public Task<ProviderStatus> CheckAsync(string? apiKey, IReadOnlyCollection<string> models, CancellationToken ct = default) =>
            Task.FromResult(new ProviderStatus(true, "ok"));
    }

    internal static async Task<string> Collect(IAsyncEnumerable<string> chunks)
    {
        var text = new System.Text.StringBuilder();
        await foreach (var chunk in chunks) text.Append(chunk);
        return text.ToString();
    }

    internal static async Task Until(Func<bool> condition, string what = "condition")
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"{what} not met within 10 s");
            await Task.Delay(10);
        }
    }
}

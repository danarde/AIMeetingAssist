using System.Runtime.CompilerServices;
using Serilog;

namespace MeetingAssist.Core.Assistant;

/// <summary>No model answered. The message is a sentence for the user.</summary>
public sealed class AnswerUnavailableException(string message, Exception? inner) : Exception(message, inner);

/// <summary>
/// A model that is given a time limit, and a second model to ask when it fails.
///
/// An Ask has a few seconds of usefulness. Without this, one busy moment at the provider was
/// either an error on the overlay or, with no time limit anywhere, a wait with no end (both seen
/// on 2026-12-29). The first model to start answering is the one that is shown; an answer that
/// has started is never thrown away for another.
/// </summary>
public sealed class ResilientAnswerModel(IAnswerModel primary, IAnswerModel? backup = null) : ICompletion, IDisposable
{
    /// <summary>
    /// How long a model may take to begin. The answer models measured begin in one to two seconds.
    /// </summary>
    public TimeSpan FirstTextTimeout { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>How long an answer may pause once it has begun.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(6);

    public string ModelId => primary.ModelId;

    /// <summary>The model that gave the last answer, when it was the backup; null otherwise.</summary>
    public string? AnsweredByBackup { get; private set; }

    /// <summary>The last answer began and then broke off.</summary>
    public bool LastWasCutShort { get; private set; }

    public AssistUsage? LastUsage { get; private set; }

    /// <exception cref="AnswerUnavailableException">Neither model answered, or both failed.</exception>
    public async IAsyncEnumerable<string> CompleteAsync(
        string system, string user, float temperature, [EnumeratorCancellation] CancellationToken ct)
    {
        AnsweredByBackup = null;
        LastWasCutShort = false;
        Exception? failure = null;
        IAnswerModel failed = primary;

        // With no backup the same model gets the second chance: a refusal is often momentary.
        foreach (var model in new[] { primary, backup ?? primary })
        {
            var begun = false;
            var brokeOff = false;

            // The limit cancels the request, not just the wait for it, so nothing is left running.
            var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var chunks = model.CompleteAsync(system, user, temperature, attempt.Token).GetAsyncEnumerator(attempt.Token);
            Task<bool>? next = null;
            try
            {
                while (true)
                {
                    bool more;
                    try
                    {
                        next = chunks.MoveNextAsync().AsTask();
                        more = await next.WaitAsync(begun ? StallTimeout : FirstTextTimeout, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        failed = model;
                        brokeOff = begun;
                        Log.Warning("{Model} failed {When}: {Reason}", model.ModelId,
                            begun ? "partway through an answer" : "before answering", Reason(model, ex));
                        break;
                    }

                    if (!more) break;

                    if (!begun)
                    {
                        begun = true;
                        AnsweredByBackup = ReferenceEquals(model, primary) ? null : model.ModelId;
                    }
                    yield return chunks.Current;
                }
            }
            finally
            {
                Release(attempt, chunks, next);
            }

            if (begun)
            {
                LastUsage = model.LastUsage;
                LastWasCutShort = brokeOff;
                yield break;
            }

            if (failure is null) Log.Warning("{Model} returned nothing", model.ModelId);
        }

        // Nothing from either without an error is an empty answer, which the caller words.
        if (failure is not null)
            throw new AnswerUnavailableException(Reason(failed, failure), failure);
    }

    private static string Reason(IAnswerModel model, Exception ex) => ex is TimeoutException
        ? $"{model.ModelId} did not answer in time"
        : $"{model.ModelId} is {model.Explain(ex)}";

    /// <summary>
    /// Ends an attempt without waiting for it. A provider client that ignores cancellation would
    /// otherwise hold up the backup, which is the very wait this class exists to end; an
    /// enumerator may not be disposed mid-step, so that follows when the step returns.
    /// </summary>
    private static void Release(CancellationTokenSource attempt, IAsyncEnumerator<string> chunks, Task<bool>? next)
    {
        _ = EndAsync();

        async Task EndAsync()
        {
            try
            {
                await attempt.CancelAsync().ConfigureAwait(false);
                if (next is not null) await next.ConfigureAwait(false);
            }
            catch { /* the attempt was given up on; how it ends does not matter */ }

            try { await chunks.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Debug(ex, "An abandoned answer did not close cleanly"); }
            attempt.Dispose();
        }
    }

    public void Dispose()
    {
        (primary as IDisposable)?.Dispose();
        (backup as IDisposable)?.Dispose();
    }
}

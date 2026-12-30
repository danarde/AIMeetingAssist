using System.Runtime.CompilerServices;
using MeetingAssist.Core.Profiles;
using MeetingAssist.Core.Transcription;
using Serilog;

namespace MeetingAssist.Core.Assistant;

public sealed record AssistRequest(
    ContextProfile Profile,
    IReadOnlyList<TranscriptSegment> History,
    IReadOnlyList<TranscriptSegment> Focus,
    string? StyleTemplate = null);

public sealed record AssistUsage(long? InputTokens, long? OutputTokens, long? TotalTokens);

public interface IAssistant
{
    string Name { get; }
    string ModelId { get; }
    IAsyncEnumerable<string> AskAsync(AssistRequest request, CancellationToken ct);
    AssistUsage? LastUsage { get; }
}

/// <summary>
/// The cue notes: the prompt in front of whichever model is configured, and a plain sentence in
/// the overlay for every way it can go wrong. Knows no provider.
/// </summary>
public sealed class CueAssistant(ResilientAnswerModel model) : IAssistant, IDisposable
{
    /// <summary>Low, so cue notes stay close to the context rather than improvising.</summary>
    private const float Temperature = 0.3f;

    public string Name => "cue-notes";
    public string ModelId => model.ModelId;
    public AssistUsage? LastUsage => model.LastUsage;

    public async IAsyncEnumerable<string> AskAsync(
        AssistRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        // Stable prefix first, volatile content second — see PromptBuilder.
        var chunks = model.CompleteAsync(
            PromptBuilder.BuildSystem(request.Profile, request.StyleTemplate),
            PromptBuilder.BuildUser(request.History, request.Focus, request.Profile),
            Temperature, ct).GetAsyncEnumerator(ct);

        var begun = false;
        string? problem = null;

        await using (chunks.ConfigureAwait(false))
        {
            while (true)
            {
                // C# forbids yielding from a catch, so the failure is worded below.
                try
                {
                    if (!await chunks.MoveNextAsync().ConfigureAwait(false)) break;
                }
                catch (AnswerUnavailableException ex)
                {
                    Log.Error(ex, "No model answered the Ask");
                    problem = ex.Message;
                    break;
                }

                if (!begun && model.AnsweredByBackup is { } backup)
                    yield return $"- Note: answered by the backup model ({backup}); check any figures\n";

                begun = true;
                yield return chunks.Current;
            }
        }

        // A blank panel mid-meeting is the failure that actually hurts (spec FR-6.6).
        if (problem is not null) yield return $"- No answer: {problem}. Press Ask again";
        else if (!begun) yield return "- No answer — press Ask again";
        else if (model.LastWasCutShort) yield return "\n- (cut short; press Ask again for the rest)";
    }

    public void Dispose() => model.Dispose();
}

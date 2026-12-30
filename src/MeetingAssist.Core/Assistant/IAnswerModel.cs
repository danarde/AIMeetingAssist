namespace MeetingAssist.Core.Assistant;

/// <summary>
/// One system + user exchange, streamed. The cue notes are built on it, and so is the mock
/// counterpart, which needs the same model and recovery but its own prompt and a livelier
/// temperature.
/// </summary>
public interface ICompletion
{
    /// <summary>Yields nothing at all when the model produced nothing.</summary>
    IAsyncEnumerable<string> CompleteAsync(string system, string user, float temperature, CancellationToken ct);
}

/// <summary>
/// A provider's language model: all a new answer provider has to supply. Time limits, the backup
/// model and the prompt are not its business; see <see cref="ResilientAnswerModel"/> and
/// <see cref="CueAssistant"/>.
/// </summary>
public interface IAnswerModel : ICompletion
{
    string ModelId { get; }

    AssistUsage? LastUsage { get; }

    /// <summary>
    /// The failure as a few words the user can act on ("overloaded", "over its quota"), since each
    /// provider words its errors in its own way.
    /// </summary>
    string Explain(Exception error);
}

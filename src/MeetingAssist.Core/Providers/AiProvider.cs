using MeetingAssist.Core.Assistant;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Transcription;

namespace MeetingAssist.Core.Providers;

/// <summary>
/// A company whose AI the app can use: what it is called, where its key is kept, and how to
/// test that key. What it can do is said by the two interfaces below; one class may do both.
///
/// To change provider: write a class that implements <see cref="ITranscriptionProvider"/>,
/// <see cref="IAnswerProvider"/> or both, then name it in <see cref="AiProviders"/>. The Keys
/// page, the warnings and Get started all read from here, so none of them needs editing.
/// To change model, no code is needed at all: the model ids are boxes on the Keys page.
/// </summary>
public interface IAiProvider
{
    /// <summary>Short and stable: it prefixes the names its model choices are stored under.</summary>
    string Id { get; }

    /// <summary>As the user reads it, e.g. "Google Gemini".</summary>
    string DisplayName { get; }

    /// <summary>The name of its key in the encrypted <see cref="SecretStore"/>.</summary>
    string KeyName { get; }

    /// <summary>
    /// The environment variable that overrides the stored key. It names this app, never just the
    /// provider: a general one, such as GEMINI_API_KEY, may belong to another project of the
    /// user's, and it silently replaced the key saved here with one on the free tier.
    /// </summary>
    string KeyVariable { get; }

    /// <summary>Where the user makes a key.</summary>
    string KeysUrl { get; }

    /// <summary>The cheapest call that proves the key works and can use <paramref name="models"/>.</summary>
    Task<ProviderStatus> CheckAsync(string? apiKey, IReadOnlyCollection<string> models, CancellationToken ct = default);
}

/// <summary>A provider that turns speech into text.</summary>
public interface ITranscriptionProvider : IAiProvider
{
    string DefaultTranscriptionModel { get; }

    /// <summary>How many vocabulary terms a request may carry; the rest are left out.</summary>
    int MaxVocabularyTerms { get; }

    /// <summary>How lines are joined into requests, which depends on what the provider limits.</summary>
    JoinOptions Join { get; }

    ITranscriber CreateTranscriber(string apiKey);
}

/// <summary>A provider that writes the answers, and plays the other party in a rehearsal.</summary>
public interface IAnswerProvider : IAiProvider
{
    string DefaultAnswerModel { get; }

    /// <summary>Asked when the answer model is overloaded or silent, or null for none.</summary>
    string? DefaultBackupModel { get; }

    IAnswerModel CreateAnswerModel(string apiKey, string modelId);
}

/// <summary>Which provider does what. These two lines are the whole choice.</summary>
public static class AiProviders
{
    public static ITranscriptionProvider Transcription { get; } = GoogleProvider.Instance;

    public static IAnswerProvider Answers { get; } = GoogleProvider.Instance;

    /// <summary>Each provider in use once, however many jobs it has: one key box per entry.</summary>
    public static IReadOnlyList<IAiProvider> InUse { get; } =
        new IAiProvider[] { Transcription, Answers }.DistinctBy(p => p.Id).ToList();

    /// <summary>What a provider does for this app, for a sentence: "turns speech into text and …".</summary>
    public static string JobsOf(IAiProvider provider, ITranscriptionProvider transcription, IAnswerProvider answers)
    {
        var jobs = new List<string>();
        if (provider.Id == transcription.Id) jobs.Add("turns speech into text");
        if (provider.Id == answers.Id) jobs.Add("writes the notes and plays the other side when you rehearse");
        return string.Join(", ", jobs);
    }

    public static string JobsOf(IAiProvider provider) => JobsOf(provider, Transcription, Answers);

    /// <summary>
    /// The answer model with its time limits and its backup, ready to use. Each call builds a new
    /// one, so a rehearsal and the notes never share state.
    /// </summary>
    public static ResilientAnswerModel CreateAnswerModel(AppConfig config)
    {
        var key = config.RequireKey(Answers);
        var backup = config.BackupModel is { } id && id != config.AnswerModel
            ? Answers.CreateAnswerModel(key, id)
            : null;
        return new ResilientAnswerModel(Answers.CreateAnswerModel(key, config.AnswerModel), backup);
    }
}

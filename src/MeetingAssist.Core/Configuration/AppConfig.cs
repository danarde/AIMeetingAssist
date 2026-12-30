using System.Text.Json;
using MeetingAssist.Core.Profiles;
using MeetingAssist.Core.Providers;
using MeetingAssist.Core.Transcription;

namespace MeetingAssist.Core.Configuration;

/// <summary>
/// Shared configuration for both executables. Keys come from the DPAPI-encrypted store
/// (spec FR-10.1) or from environment variables. Either way they live outside the repository
/// and never appear on a command line, since command lines are visible to any process listing.
/// </summary>
public sealed class AppConfig
{
    /// <summary>Typed as the backup model to have none; an empty box means the default.</summary>
    public const string NoBackup = "none";

    /// <summary>
    /// The model that writes the answers, the one asked when it fails (null for none), and the
    /// one that transcribes. Plain strings, so a new model needs no code change (spec D18).
    /// </summary>
    public string AnswerModel { get; init; } = AiProviders.Answers.DefaultAnswerModel;
    public string? BackupModel { get; init; } = AiProviders.Answers.DefaultBackupModel;
    public string TranscriptionModel { get; init; } = AiProviders.Transcription.DefaultTranscriptionModel;

    /// <summary>
    /// Keys for the providers on trial (backlog §8). Environment only: they are used by the
    /// spike's <c>compare</c>, and get a class in <c>Providers/</c> if one is adopted.
    /// </summary>
    public string? XaiApiKey { get; init; }
    public string? ElevenLabsApiKey { get; init; }
    public string ProfilePath { get; init; } = "profile.json";
    public string FixturesRoot { get; init; } = "fixtures";

    /// <summary>
    /// The encrypted store these values came from, so a settings UI can edit the same instance
    /// rather than a second copy. Null when the config was assembled by hand, as in tests.
    /// </summary>
    public SecretStore? Secrets { get; init; }

    /// <summary>
    /// The plaintext secrets file. No longer read at runtime — it is an <b>import</b> path:
    /// drop keys here by hand and the next start moves them into the encrypted store and
    /// deletes this file. Superseded by the Keys tab in Settings for normal use; kept for a
    /// one-shot import of keys entered outside the app.
    /// </summary>
    public static string SecretsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MeetingAssist", "secrets.local.json");

    public static AppConfig FromEnvironment() => From(SecretStore.Load());

    /// <summary>Overload for tests, which must not touch the real user's store.</summary>
    public static AppConfig From(SecretStore secrets) =>
        // Environment wins, so a one-off override needs no store edit at all.
        new()
        {
            Secrets = secrets,
            XaiApiKey = Variable("XAI_API_KEY"),
            ElevenLabsApiKey = Variable("ELEVENLABS_API_KEY"),
            AnswerModel = Variable("MA_ANSWER_MODEL") ?? secrets.Get(AnswerModelName) ?? AiProviders.Answers.DefaultAnswerModel,
            BackupModel = (Variable("MA_BACKUP_MODEL") ?? secrets.Get(BackupModelName) ?? AiProviders.Answers.DefaultBackupModel)
                is { } backup && !backup.Equals(NoBackup, StringComparison.OrdinalIgnoreCase) ? backup : null,
            TranscriptionModel = Variable("MA_STT_MODEL") ?? secrets.Get(TranscriptionModelName)
                ?? AiProviders.Transcription.DefaultTranscriptionModel,
            ProfilePath = Variable("MA_PROFILE") ?? "profile.json"
        };

    /// <summary>
    /// Where a model choice is stored: under the provider it belongs to, so that a change of
    /// provider starts on that provider's own default rather than on another's model id.
    /// </summary>
    public static string AnswerModelName => $"{AiProviders.Answers.Id}.answerModel";
    public static string BackupModelName => $"{AiProviders.Answers.Id}.backupModel";
    public static string TranscriptionModelName => $"{AiProviders.Transcription.Id}.transcriptionModel";

    /// <summary>
    /// Stores a model choice, or nothing when it is the default. Storing the default would freeze
    /// it: an update that moves to a better one would never reach whoever had once pressed Save.
    /// </summary>
    public static void StoreModel(SecretStore secrets, string name, string typed, string? defaultModel) =>
        secrets.Set(name, typed.Trim().Equals(defaultModel, StringComparison.OrdinalIgnoreCase) ? null : typed);

    /// <summary>The provider's key: from its own environment variable, else from the store.</summary>
    public string? KeyFor(IAiProvider provider) =>
        Variable(provider.KeyVariable) ?? Secrets?.Get(provider.KeyName);

    public string RequireKey(IAiProvider provider) => KeyFor(provider)
        ?? throw new InvalidOperationException(
            $"There is no {provider.DisplayName} key. Add it on the app's Keys page, or set {provider.KeyVariable}.");

    /// <summary>How the meeting is transcribed: the configured model, and the provider's own pacing.</summary>
    public TranscriptionOptions TranscriptionFor(string language, string vocabulary) => new()
    {
        ModelId = TranscriptionModel,
        Language = language,
        Vocabulary = vocabulary,
        Join = AiProviders.Transcription.Join
    };

    private static string? Variable(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>Loads the profile, writing a sample one on first run so nothing blocks.</summary>
    public ContextProfile LoadProfile()
    {
        if (File.Exists(ProfilePath)) return ContextProfile.Load(ProfilePath);

        var sample = ContextProfile.Sample();
        sample.Save(ProfilePath);
        Console.WriteLine($"No profile found — wrote a sample to {Path.GetFullPath(ProfilePath)}");
        Console.WriteLine("Edit it before drawing conclusions about answer quality.\n");
        return sample;
    }
}

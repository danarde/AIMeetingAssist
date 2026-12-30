using System.Runtime.CompilerServices;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Profiles;
using MeetingAssist.Core.Providers;

namespace MeetingAssist.Tests;

/// <summary>Which key and which models are used, and that both can change without the code.</summary>
public sealed class AppConfigTests : IDisposable
{
    private static readonly string[] Variables =
        ["AI_MEETING_ASSIST_GEMINI_API_KEY", "GEMINI_API_KEY", "GOOGLE_API_KEY", "MA_ANSWER_MODEL", "MA_BACKUP_MODEL", "MA_STT_MODEL"];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MeetingAssistTests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _original = Variables.ToDictionary(v => v, Environment.GetEnvironmentVariable);
    private readonly SecretStore _secrets;

    public AppConfigTests()
    {
        // The developer's own keys must neither be read by a test nor decide its result.
        foreach (var variable in Variables) Environment.SetEnvironmentVariable(variable, null);
        Directory.CreateDirectory(_folder);
        _secrets = SecretStore.Load(Path.Combine(_folder, "secrets.dat"), Path.Combine(_folder, "none.json"));
    }

    public void Dispose()
    {
        foreach (var (name, value) in _original) Environment.SetEnvironmentVariable(name, value);
        Directory.Delete(_folder, recursive: true);
    }

    private string? Key() => AppConfig.From(_secrets).KeyFor(GoogleProvider.Instance);

    [Fact]
    public void Another_projects_Gemini_key_is_never_used()
    {
        // GEMINI_API_KEY on this machine was a free one, and it silently won over the saved key.
        Environment.SetEnvironmentVariable("GEMINI_API_KEY", "another-project");
        Environment.SetEnvironmentVariable("GOOGLE_API_KEY", "another-project");
        Assert.Null(Key());

        _secrets.Set(SecretStore.GeminiApiKey, "saved-in-the-app");
        Assert.Equal("saved-in-the-app", Key());

        Environment.SetEnvironmentVariable("AI_MEETING_ASSIST_GEMINI_API_KEY", " named-for-this-app ");
        Assert.Equal("named-for-this-app", Key());
    }

    [Fact]
    public void A_missing_key_says_where_to_put_it()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => AppConfig.From(_secrets).RequireKey(GoogleProvider.Instance));

        Assert.Contains("Keys page", error.Message);
        Assert.Contains("AI_MEETING_ASSIST_GEMINI_API_KEY", error.Message);
    }

    [Fact]
    public void Saving_the_default_model_does_not_pin_it()
    {
        // Or an update with a better default would never reach anyone who had pressed Save.
        AppConfig.StoreModel(_secrets, AppConfig.AnswerModelName, " model-1 ", "model-1");
        Assert.Null(_secrets.Get(AppConfig.AnswerModelName));

        AppConfig.StoreModel(_secrets, AppConfig.AnswerModelName, "model-2", "model-1");
        Assert.Equal("model-2", AppConfig.From(_secrets).AnswerModel);

        AppConfig.StoreModel(_secrets, AppConfig.AnswerModelName, "", "model-1");
        Assert.Equal(AiProviders.Answers.DefaultAnswerModel, AppConfig.From(_secrets).AnswerModel);
    }

    [Fact]
    public void The_models_can_be_changed_and_the_backup_turned_off()
    {
        Assert.Equal(AiProviders.Answers.DefaultBackupModel, AppConfig.From(_secrets).BackupModel);

        _secrets.Set(AppConfig.BackupModelName, "None");
        Environment.SetEnvironmentVariable("MA_STT_MODEL", "transcribe-9");
        var config = AppConfig.From(_secrets);

        Assert.Null(config.BackupModel);
        Assert.Equal("transcribe-9", config.TranscriptionFor("en", "").ModelId);
        Assert.Same(AiProviders.Transcription.Join, config.TranscriptionFor("en", "").Join);
    }

    [Fact]
    public void A_key_test_names_the_models_the_key_cannot_use()
    {
        Assert.True(GoogleProvider.Judge(["m1", "m2"], ["M1", "m2"]).Ok);

        var missing = GoogleProvider.Judge(["m1"], ["m1", "m9"]);
        Assert.False(missing.Ok);
        Assert.Contains("m9", missing.Detail);
        Assert.False(GoogleProvider.Judge([], ["m1"]).Ok);
    }

    [Fact]
    public void A_failed_key_test_never_shows_the_key()
    {
        const string key = "AIzaTESTONLYnotarealkey";
        Assert.Equal("bad key *** given", ProviderStatus.Describe(new InvalidOperationException($"bad key {key} given"), key));
    }

    [Fact]
    public void The_sample_profile_in_the_repository_can_be_opened()
    {
        // It had unescaped quotes, so copying it as the README says gave a file the app refused.
        var profile = ContextProfile.Load(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "profile.sample.json"));

        Assert.Contains("\"Too expensive\"", profile.Questions);
        Assert.Contains("Acme Pulse", profile.Vocabulary);

        static string ThisFile([CallerFilePath] string path = "") => path;
    }
}

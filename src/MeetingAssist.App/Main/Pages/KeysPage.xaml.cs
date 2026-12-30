using System.Windows.Controls;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Providers;

namespace MeetingAssist.App.Main.Pages;

/// <summary>
/// Built from <see cref="AiProviders"/>: one key box per provider in use, so a change of provider
/// changes this page without editing it.
/// </summary>
public partial class KeysPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;
    private readonly List<ProviderKeyBox> _keys;

    public KeysPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();

        Lead.Text = string.Join(" ", AiProviders.InUse.Select(p => $"{p.DisplayName} {AiProviders.JobsOf(p)}."));

        _keys = [.. AiProviders.InUse.Select(p => new ProviderKeyBox(p, Host.Secrets, () => ModelsOf(p)))];
        foreach (var box in _keys) KeyBoxes.Children.Add(box);
    }

    private IMainHost Host => _shell.Host;

    /// <summary>The key to test a provider with: typed here, else the one a meeting would use.</summary>
    public string? KeyToTest(IAiProvider provider) =>
        _keys.FirstOrDefault(k => k.Provider.Id == provider.Id) is { } box
            ? box.KeyToTest
            : AppConfig.From(Host.Secrets).KeyFor(provider);

    /// <summary>The models typed now that belong to a provider; an empty box is its default.</summary>
    private IReadOnlyCollection<string> ModelsOf(IAiProvider provider)
    {
        var models = new List<string>();
        if (provider.Id == AiProviders.Transcription.Id)
            models.Add(Typed(TranscriptionModel, AiProviders.Transcription.DefaultTranscriptionModel));
        if (provider.Id == AiProviders.Answers.Id)
        {
            models.Add(Typed(AnswerModel, AiProviders.Answers.DefaultAnswerModel));
            var backup = Typed(BackupModel, AiProviders.Answers.DefaultBackupModel ?? "");
            if (!backup.Equals(AppConfig.NoBackup, StringComparison.OrdinalIgnoreCase)) models.Add(backup);
        }
        return models;

        static string Typed(TextBox box, string fallback) =>
            string.IsNullOrWhiteSpace(box.Text) ? fallback : box.Text.Trim();
    }

    public void Load()
    {
        foreach (var box in _keys) box.Load();

        AnswerModel.Text = Host.Secrets.Get(AppConfig.AnswerModelName) ?? AiProviders.Answers.DefaultAnswerModel;
        BackupModel.Text = Host.Secrets.Get(AppConfig.BackupModelName) ?? AiProviders.Answers.DefaultBackupModel ?? AppConfig.NoBackup;
        TranscriptionModel.Text = Host.Secrets.Get(AppConfig.TranscriptionModelName)
                                  ?? AiProviders.Transcription.DefaultTranscriptionModel;

        KeyNotice.Text = Host.Secrets.Migration switch
        {
            SecretMigration.Completed =>
                "Keys were imported from the old plaintext file, which has been deleted.",
            SecretMigration.Incomplete =>
                $"A plaintext copy of the keys is still at {AppConfig.SecretsPath} — the import "
                + "did not complete. Delete it once the keys here are working.",
            _ => ""
        };
    }

    public void Save()
    {
        foreach (var box in _keys) box.Save();

        AppConfig.StoreModel(Host.Secrets, AppConfig.AnswerModelName, AnswerModel.Text, AiProviders.Answers.DefaultAnswerModel);
        AppConfig.StoreModel(Host.Secrets, AppConfig.BackupModelName, BackupModel.Text, AiProviders.Answers.DefaultBackupModel);
        AppConfig.StoreModel(Host.Secrets, AppConfig.TranscriptionModelName, TranscriptionModel.Text,
            AiProviders.Transcription.DefaultTranscriptionModel);

        if (!Host.Secrets.Save()) _shell.Warn("Could not write the encrypted key store.");
    }
}

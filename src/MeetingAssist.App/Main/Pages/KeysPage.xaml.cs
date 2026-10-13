using System.Windows;
using System.Windows.Controls;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Transcription;

namespace MeetingAssist.App.Main.Pages;

public partial class KeysPage : UserControl, ISettingsPage
{
    private readonly IShell _shell;

    public KeysPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
    }

    private IMainHost Host => _shell.Host;

    /// <summary>The Gemini key a test should use: the one typed here, else the one stored.</summary>
    public string? GeminiKeyToTest =>
        GeminiKey.Password is { Length: > 0 } typed ? typed : Host.Secrets.Get(SecretStore.GeminiApiKey);

    private string? GroqKeyToTest =>
        GroqKey.Password is { Length: > 0 } typed ? typed : Host.Secrets.Get(SecretStore.GroqApiKey);

    public void Load()
    {
        // A saved key leaves its box: what is stored is shown masked below it instead.
        GroqKey.Clear();
        GeminiKey.Clear();

        GroqCurrent.Text = $"Stored: {SecretStore.Mask(Host.Secrets.Get(SecretStore.GroqApiKey))}";
        GroqPlanPicker.SelectedIndex = Host.Settings.GroqPlan == GroqPlan.Developer ? 1 : 0;
        GeminiCurrent.Text = $"Stored: {SecretStore.Mask(Host.Secrets.Get(SecretStore.GeminiApiKey))}";

        GeminiModel.Text = Host.Secrets.Get(SecretStore.GeminiModel) ?? AppConfig.DefaultGeminiModel;
        SttModel.Text = Host.Secrets.Get(SecretStore.SttModel) ?? "whisper-large-v3-turbo";

        KeyNotice.Text = Host.Secrets.Migration switch
        {
            SecretMigration.Completed =>
                "Keys were imported from the old plaintext file, which has been deleted.",
            SecretMigration.Incomplete =>
                $"A plaintext copy of the keys is still at {AppConfig.SecretsPath} — the import "
                + "did not complete. Delete it once the keys here are working.",
            _ => ""
        };

        foreach (var (name, box) in new[]
                 {
                     ("GROQ_API_KEY", GroqStatus),
                     ("GEMINI_API_KEY", GeminiStatus)
                 })
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 })
                box.Text = $"{name} is set and overrides this";
        }
    }

    public void Save()
    {
        // An empty box means "keep what is stored", not "delete the key": otherwise opening the
        // window and pressing Save would wipe both keys.
        if (GroqKey.Password is { Length: > 0 } groq) Host.Secrets.Set(SecretStore.GroqApiKey, groq);
        if (GeminiKey.Password is { Length: > 0 } gemini) Host.Secrets.Set(SecretStore.GeminiApiKey, gemini);

        Host.Secrets.Set(SecretStore.GeminiModel, GeminiModel.Text);
        Host.Secrets.Set(SecretStore.SttModel, SttModel.Text);

        if (!Host.Secrets.Save()) _shell.Warn("Could not write the encrypted key store.");

        Host.Settings.GroqPlan = GroqPlanPicker.SelectedIndex == 1 ? GroqPlan.Developer : GroqPlan.Free;
    }

    private async void OnTestGroq(object sender, RoutedEventArgs e)
    {
        var key = GroqKeyToTest;
        await RunCheck(GroqStatus, () => ProviderCheck.GroqAsync(key));
    }

    private async void OnTestGemini(object sender, RoutedEventArgs e)
    {
        var key = GeminiKeyToTest;
        var model = GeminiModel.Text.Trim();
        await RunCheck(GeminiStatus, () => ProviderCheck.GeminiAsync(key, model));
    }

    private static async Task RunCheck(TextBlock status, Func<Task<ProviderStatus>> check)
    {
        status.Text = "Checking…";
        status.Foreground = Palette.Of("Accent");

        var result = await check();

        status.Text = result.Detail;
        status.Foreground = Palette.Of(result.Ok ? "Ok" : "Bad");
    }
}

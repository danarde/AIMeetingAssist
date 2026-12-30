using System.Windows;
using System.Windows.Controls;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Providers;

namespace MeetingAssist.App.Main.Pages;

public partial class ProviderKeyBox : UserControl
{
    private readonly SecretStore _secrets;
    private readonly Func<IReadOnlyCollection<string>> _models;

    /// <param name="models">The model ids a test should look for, as typed on the page now.</param>
    public ProviderKeyBox(IAiProvider provider, SecretStore secrets, Func<IReadOnlyCollection<string>> models)
    {
        Provider = provider;
        _secrets = secrets;
        _models = models;
        InitializeComponent();
        Title.Text = $"{provider.DisplayName} API key";
    }

    public IAiProvider Provider { get; }

    /// <summary>The key a test should use: the one typed here, else the one a meeting would use.</summary>
    public string? KeyToTest => Key.Password is { Length: > 0 } typed ? typed : AppConfig.From(_secrets).KeyFor(Provider);

    public void Load()
    {
        // A saved key leaves its box: what is stored is shown masked below it instead.
        Key.Clear();
        Current.Text = $"Stored: {SecretStore.Mask(_secrets.Get(Provider.KeyName))}";

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Provider.KeyVariable)))
            Current.Text = $"In use: the key in the environment variable {Provider.KeyVariable}, which overrides the one stored here "
                           + $"({SecretStore.Mask(_secrets.Get(Provider.KeyName))}).";
    }

    /// <summary>An empty box means "keep what is stored", not "delete the key".</summary>
    public void Save()
    {
        if (Key.Password is { Length: > 0 } typed) _secrets.Set(Provider.KeyName, typed);
    }

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        Outcome.Text = "Checking…";
        Outcome.Foreground = Palette.Of("Accent");

        var result = await Provider.CheckAsync(KeyToTest, _models());

        Outcome.Text = result.Detail;
        Outcome.Foreground = Palette.Of(result.Ok ? "Ok" : "Bad");
    }
}

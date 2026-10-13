using System.Windows;
using System.Windows.Controls;
using MeetingAssist.Core.Mock;
using MeetingAssist.Core.Profiles;
using Serilog;

namespace MeetingAssist.App.Main.Pages;

/// <summary>
/// The voice is a setting; the brief belongs to the profile being edited, so it is saved with
/// that profile and counts towards its unsaved changes.
/// </summary>
public partial class RehearsalPage : UserControl, ISettingsPage, IProfileFields
{
    private readonly IShell _shell;
    private readonly ProfileEditor _profile;
    private readonly Func<string?> _geminiKey;

    /// <param name="geminiKey">The Gemini key to test the voice with: typed on Keys, or stored.</param>
    public RehearsalPage(IShell shell, ProfileEditor profile, Func<string?> geminiKey)
    {
        _shell = shell;
        _profile = profile;
        _geminiKey = geminiKey;
        InitializeComponent();
        profile.Add(this);
    }

    private IMainHost Host => _shell.Host;

    /// <summary>One entry of the voice box: an engine and a voice of it, null for its default.</summary>
    private sealed record VoiceChoice(VoiceEngine Engine, string? Name, string Label)
    {
        public override string ToString() => Label;
    }

    public void Load()
    {
        var choices = GeminiVoice.Voices
            .Select(name => new VoiceChoice(VoiceEngine.Gemini, name,
                name == GeminiVoice.DefaultVoice ? $"Gemini: {name} (default)" : $"Gemini: {name}"))
            .Append(new VoiceChoice(VoiceEngine.Windows, null, "Windows: automatic (matches the profile language)"))
            .Concat(WindowsVoice.Installed().Select(name => new VoiceChoice(VoiceEngine.Windows, name, $"Windows: {name}")))
            .ToList();

        var engine = Host.Settings.MockVoiceEngine;
        var saved = Host.Settings.MockVoiceName;
        if (engine == VoiceEngine.Gemini) saved ??= GeminiVoice.DefaultVoice;

        // A saved voice that is no longer offered stays listed, so saving without touching
        // this box does not quietly change it; the session falls back on its own.
        var selected = choices.FirstOrDefault(c => c.Engine == engine && c.Name == saved);
        if (selected is null)
        {
            selected = new VoiceChoice(engine, saved, $"{engine}: {saved}");
            choices.Add(selected);
        }

        MockVoice.ItemsSource = choices;
        MockVoice.SelectedItem = selected;
    }

    public void Save()
    {
        var settings = Host.Settings;
        var voice = SelectedVoice();
        settings.MockVoiceEngine = voice.Engine;
        if (voice.Engine == VoiceEngine.Gemini) settings.MockGeminiVoice = voice.Name;
        else settings.MockVoice = voice.Name;
    }

    public void Show(ContextProfile profile) => MockBrief.Text = profile.MockBrief;

    public void CopyTo(ContextProfile profile) => profile.MockBrief = MockBrief.Text;

    public bool DiffersFrom(ContextProfile profile) => MockBrief.Text != profile.MockBrief;

    private VoiceChoice SelectedVoice() =>
        MockVoice.SelectedItem as VoiceChoice ?? new VoiceChoice(VoiceEngine.Gemini, null, "");

    private async void OnTestVoice(object sender, RoutedEventArgs e)
    {
        try
        {
            var choice = SelectedVoice();

            using var voice = Voices.Create(choice.Engine, choice.Name, _profile.Draft().Language, _geminiKey());
            string? fellBack = null;
            if (voice is GeminiVoice gemini) gemini.FellBack += reason => fellBack = reason;

            _shell.Status($"Speaking with {voice.Description}…");
            await voice.SpeakAsync(
                "Hi, thanks for joining. Can you hear me clearly? Let's get started.", CancellationToken.None);

            if (fellBack is null) _shell.Status($"{voice.Description} works.");
            else _shell.Warn($"{voice.Description} could not speak ({fellBack}), so the Windows voice did.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Voice test failed");
            _shell.Warn($"The voice could not play: {ex.Message}");
        }
    }
}

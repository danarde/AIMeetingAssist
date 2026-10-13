using System.IO;
using System.Windows;
using System.Windows.Controls;
using MeetingAssist.Core.Assistant;
using MeetingAssist.Core.Profiles;

namespace MeetingAssist.App.Main.Pages;

public partial class ProfilePage : UserControl, IProfileFields
{
    private readonly IShell _shell;
    private readonly ProfileEditor _profile;

    /// <summary>Set while the picker is filled in code, so that is not taken for a choice.</summary>
    private bool _filling;

    public ProfilePage(IShell shell, ProfileEditor profile)
    {
        _shell = shell;
        _profile = profile;
        InitializeComponent();

        profile.Changed += FillPicker;
        FillPicker();
        profile.Add(this);
    }

    private IMainHost Host => _shell.Host;

    public void Show(ContextProfile profile)
    {
        MeetingText.Text = profile.Meeting;
        AboutMe.Text = profile.AboutMe;
        Questions.Text = profile.Questions;
        Vocabulary.Text = profile.Vocabulary;
        LanguageCode.Text = profile.Language;
        MicLabel.Text = profile.MicLabel;
        LoopbackLabel.Text = profile.LoopbackLabel;
        AnswerStyle.Text = profile.AnswerStyle;
        UpdateVocabularyCount();
    }

    public void CopyTo(ContextProfile profile)
    {
        profile.Meeting = MeetingText.Text;
        profile.AboutMe = AboutMe.Text;
        profile.Questions = Questions.Text;
        profile.Vocabulary = Vocabulary.Text;
        profile.Language = string.IsNullOrWhiteSpace(LanguageCode.Text) ? "en" : LanguageCode.Text.Trim();
        profile.MicLabel = Blank(MicLabel.Text, "You");
        profile.LoopbackLabel = Blank(LoopbackLabel.Text, "Other side");
        profile.AnswerStyle = AnswerStyle.Text;

        static string Blank(string value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    public bool DiffersFrom(ContextProfile profile) =>
        MeetingText.Text != profile.Meeting
        || AboutMe.Text != profile.AboutMe
        || Questions.Text != profile.Questions
        || Vocabulary.Text != profile.Vocabulary
        || LanguageCode.Text != profile.Language
        || MicLabel.Text != profile.MicLabel
        || LoopbackLabel.Text != profile.LoopbackLabel
        || AnswerStyle.Text != profile.AnswerStyle;

    private void FillPicker()
    {
        _filling = true;
        ProfilePicker.Show(_profile.Choices());
        _filling = false;
    }

    private void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && ProfilePicker.SelectedItem is string name) _profile.Choose(name);
    }

    private void OnNewProfile(object sender, RoutedEventArgs e)
    {
        if (_shell.Prompt("Name for the new profile:", "New profile") is not { } name) return;

        if (Host.Profiles.Exists(name))
        {
            _shell.Warn($"A profile called “{name}” already exists.");
            return;
        }

        var profile = ContextProfile.Sample();
        profile.Name = ProfileLibrary.Sanitize(name);

        if (!Host.Profiles.Save(profile))
        {
            _shell.Warn("Could not write the new profile.");
            return;
        }

        _profile.Open(profile);
        _shell.Status($"Created “{profile.Name}”.");
    }

    private void OnDuplicateProfile(object sender, RoutedEventArgs e)
    {
        var current = _profile.Editing.Name;
        if (_shell.Prompt($"Copy “{current}” to:", "Duplicate profile") is not { } name) return;

        var copy = Host.Profiles.Duplicate(current, name);
        if (copy is null)
        {
            _shell.Warn($"Could not create “{name}” — the name may already be taken.");
            return;
        }

        _profile.Open(copy);
        _shell.Status($"Duplicated to “{copy.Name}”.");
    }

    /// <summary>
    /// Makes a new profile from the JSON an AI chat wrote (see skills/meeting-profile). It never
    /// replaces an existing profile: a name that is taken is asked for again, so a paste can
    /// only add.
    /// </summary>
    private void OnPasteProfile(object sender, RoutedEventArgs e)
    {
        ContextProfile pasted;
        try
        {
            pasted = ContextProfile.FromJson(Clipboard.ContainsText() ? Clipboard.GetText() : "");
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Runtime.InteropServices.ExternalException)
        {
            _shell.Warn($"The clipboard does not hold a profile ({ex.Message}). Copy the whole JSON the AI wrote, then paste again.");
            return;
        }

        if (!_profile.MayDiscardEdits()) return;

        var name = pasted.Name;
        while (string.IsNullOrWhiteSpace(name) || name == ProfileLibrary.DefaultName || Host.Profiles.Exists(name))
        {
            var why = Host.Profiles.Exists(name) ? $"“{name}” already exists. " : "";
            if (_shell.Prompt($"{why}Name for the pasted profile:", "Paste profile") is not { } typed) return;
            name = typed;
        }

        pasted.Name = ProfileLibrary.Sanitize(name);
        if (!Host.Profiles.Save(pasted))
        {
            _shell.Warn("Could not write the pasted profile.");
            return;
        }

        _profile.Open(pasted);
        _shell.Status($"Created “{pasted.Name}” from the pasted profile. Read it through before the meeting.");
    }

    private void OnDeleteProfile(object sender, RoutedEventArgs e)
    {
        if (!_shell.Confirm($"Delete the profile “{_profile.Editing.Name}”? This cannot be undone.", "Delete profile"))
            return;

        if (!Host.Profiles.Delete(_profile.Editing.Name))
        {
            _shell.Warn("Could not delete it. The last remaining profile is always kept.");
            return;
        }

        _profile.Open(Host.Profiles.Load(Host.Profiles.Names().FirstOrDefault()));
        _shell.Status("Deleted.");
    }

    private void OnVocabularyChanged(object sender, TextChangedEventArgs e) => UpdateVocabularyCount();

    private void UpdateVocabularyCount()
    {
        // Whisper truncates the prompt at ~224 tokens without saying so, and the symptom is
        // silently worse recognition of exactly the words that were added last.
        var chars = Vocabulary.Text.Length;
        var estimatedTokens = chars / 4;

        VocabularyCount.Text = estimatedTokens > 224
            ? $"{chars} characters, roughly {estimatedTokens} tokens — over the ~224-token cap; "
              + "everything past it is dropped without warning. Trim it."
            : $"{chars} characters, roughly {estimatedTokens} of ~224 tokens. "
              + "Proper nouns, product names and attendee names help most.";

        VocabularyCount.Foreground = Palette.Of(estimatedTokens > 224 ? "Warn" : "Muted");
    }

    private void OnLoadDefaultStyle(object sender, RoutedEventArgs e) =>
        AnswerStyle.Text = PromptBuilder.DefaultStyle;

    private void OnClearStyle(object sender, RoutedEventArgs e) => AnswerStyle.Text = "";

    private void OnOpenLink(object sender, RoutedEventArgs e) => Links.Open(sender, e);
}

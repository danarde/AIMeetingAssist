using Google.GenAI;
using Google.GenAI.Types;
using MeetingAssist.Core.Assistant;
using MeetingAssist.Core.Configuration;
using MeetingAssist.Core.Transcription;
using Serilog;

namespace MeetingAssist.Core.Providers;

/// <summary>Google's Gemini API with one AI Studio key: transcription, answers and rehearsal voices.</summary>
public sealed class GoogleProvider : ITranscriptionProvider, IAnswerProvider
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    public static GoogleProvider Instance { get; } = new();

    private GoogleProvider() { }

    public string Id => "google";
    public string DisplayName => "Google Gemini";
    public string KeyName => SecretStore.GeminiApiKey;
    public string KeyVariable => "AI_MEETING_ASSIST_GEMINI_API_KEY";
    public string KeysUrl => "https://aistudio.google.com/apikey";

    public string DefaultTranscriptionModel => GeminiTranscriber.DefaultModel;

    public int MaxVocabularyTerms => GeminiTranscriber.MaxTerms;

    /// <summary>General availability 2026-12-18, chosen by the user.</summary>
    public string DefaultAnswerModel => "gemini-helium";

    /// <summary>
    /// A small model on purpose. On 2026-12-29 Helium, 3.6 Flash and 3.8 Flash were all overloaded
    /// at the same time while this one kept answering, and it answered 5 of 5 late questions
    /// correctly in an invented hour-long meeting. An earlier comparison saw it invent figures,
    /// so an answer from it says so.
    /// </summary>
    public string? DefaultBackupModel => "gemini-3.5-flash-lite";

    /// <summary>
    /// The first paid tier allows 1,500 transcription requests a day. One request per line spent
    /// that in 72 minutes of a real meeting (1,244 lines an hour); joined, it lasts nearly three
    /// hours (about 530 an hour).
    /// </summary>
    public JoinOptions Join { get; } = new();

    public ITranscriber CreateTranscriber(string apiKey) => new GeminiTranscriber(apiKey);

    public IAnswerModel CreateAnswerModel(string apiKey, string modelId) => new GeminiAnswerModel(apiKey, modelId);

    /// <summary>
    /// Lists the models: free, and it proves the key, the network and the endpoint together. Model
    /// ids move faster than any document (spec O1), so the useful answer is not "the key works" but
    /// "the key works *and* the models you configured are there".
    /// </summary>
    public async Task<ProviderStatus> CheckAsync(
        string? apiKey, IReadOnlyCollection<string> models, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return new ProviderStatus(false, "No key set");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CheckTimeout);

        try
        {
            using var client = new Client(apiKey: apiKey.Trim());

            var names = new List<string>();
            await foreach (var model in (await client.Models
                .ListAsync(new ListModelsConfig { QueryBase = true }, timeout.Token).ConfigureAwait(false))
                .WithCancellation(timeout.Token).ConfigureAwait(false))
            {
                if (model.Name is { Length: > 0 } name) names.Add(name.Replace("models/", ""));
                if (names.Count >= 500) break;
            }

            return Judge(names, models);
        }
        catch (Exception ex)
        {
            var reason = ProviderStatus.Describe(ex, apiKey);
            Log.Warning("Gemini key check failed: {Reason}", reason);
            return new ProviderStatus(false, reason);
        }
    }

    /// <summary>What a listing says about the models the user configured.</summary>
    public static ProviderStatus Judge(IReadOnlyCollection<string> available, IReadOnlyCollection<string> wanted)
    {
        if (available.Count == 0) return new ProviderStatus(false, "Key returned no models");

        var missing = wanted
            .Where(m => m.Length > 0 && !available.Contains(m, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return missing.Count == 0
            ? new ProviderStatus(true, "Key works, and it can use these models")
            : new ProviderStatus(false, $"Key works, but it cannot use {string.Join(", ", missing)}");
    }
}

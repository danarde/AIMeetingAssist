using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MeetingAssist.Core.Transcription;

/// <summary>
/// Google's dedicated speech-to-text model through <c>generateContent</c>. Request shape from
/// ai.google.dev/gemini-api/docs/transcribe, checked 2026-12-29: the audio inline as base64, the
/// language and the custom vocabulary under <c>audioTranscriptionConfig</c>, the key in a header.
///
/// Plain HTTP rather than the SDK, so it shares the pacing, time limit and retries of every other
/// transcriber, and is tested the same way, with no key and no network.
/// </summary>
public sealed class GeminiTranscriber : HttpTranscriber
{
    public const string DefaultModel = "gemini-transcribe-1";

    /// <summary>
    /// Under the free tier's 30 a minute, so one pace fits every tier and there is no plan to
    /// choose. A meeting needs about nine once its lines are joined.
    /// </summary>
    public const int DefaultRequestsPerMinute = 27;

    public const int MaxTerms = 1000;

    /// <summary>The languages the model lists (2026-12-29), regions included.</summary>
    private static readonly string[] Languages =
        ("af-ZA am-ET ar-EG as-IN az-AZ be-BY bg-BG bn-BD bn-IN bs-BA ca-ES cmn-Hans-CN cs-CZ da-DK de-DE el-GR "
         + "en-GB en-IN en-US es-419 es-US et-EE fa-IR fi-FI fil-PH fr-FR gl-ES gu-IN ha-NG he-IL hi-IN hr-HR hu-HU "
         + "hy-AM id-ID is-IS it-IT ja-JP jv-ID ka-GE kea-CV kk-KZ km-KH kn-IN ko-KR ky-KG ln-CD lt-LT lv-LV mk-MK "
         + "ml-IN mn-MN mr-IN ms-MY mt-MT my-MM nb-NO ne-NP nl-NL or-IN pa-IN pl-PL pt-BR pt-PT ro-RO ru-RU sk-SK "
         + "sl-SI sr-RS sv-SE sw-KE te-IN tg-TJ th-TH tr-TR uk-UA uz-UZ vi-VN yue-Hant-HK").Split(' ');

    /// <summary>Where the first listed region is not the one to assume, or the code differs.</summary>
    private static readonly Dictionary<string, string> Preferred = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "en-US", ["es"] = "es-419", ["zh"] = "cmn-Hans-CN", ["no"] = "nb-NO"
    };

    public GeminiTranscriber(string apiKey, HttpClient? http = null, RateLimiter? limiter = null)
        : base(apiKey, "the Google Gemini key", http, limiter ?? new RateLimiter(DefaultRequestsPerMinute))
    {
        Http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey.Trim());
    }

    public override string Name => "google";

    protected override string Endpoint(TranscriptionOptions options) =>
        $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(options.ModelId)}:generateContent";

    protected override HttpContent BuildContent(byte[] wav, TranscriptionOptions options)
    {
        var transcription = new JsonObject();
        if (LanguageCode(options.Language) is { } language)
            transcription["languageCodes"] = new JsonArray(language);

        var terms = Keyterms.From(options.Vocabulary, MaxTerms);
        if (terms.Count > 0)
            transcription["customVocabulary"] = new JsonArray([.. terms.Select(t => (JsonNode)t)]);

        var body = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject
                {
                    ["inlineData"] = new JsonObject
                    {
                        ["mimeType"] = "audio/wav",
                        ["data"] = Convert.ToBase64String(wav)
                    }
                })
            }),
            ["generationConfig"] = new JsonObject { ["audioTranscriptionConfig"] = transcription }
        };
        return new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
    }

    /// <summary>
    /// The text parts in order. No candidate, or one without content, is silence: the model
    /// answered and heard no words.
    /// </summary>
    protected override string ReadText(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0
            || !candidates[0].TryGetProperty("content", out var content)
            || !content.TryGetProperty("parts", out var parts))
            return "";

        var text = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
            if (part.TryGetProperty("text", out var piece)) text.Append(piece.GetString());
        return text.ToString();
    }

    /// <summary>
    /// The profile's language as the model names it: "en" becomes "en-US". Null, which lets the
    /// model detect it, for a language it does not list; sending that would refuse the request.
    /// </summary>
    public static string? LanguageCode(string language)
    {
        var wanted = language.Trim();
        if (wanted.Length == 0) return null;

        return Languages.FirstOrDefault(l => l.Equals(wanted, StringComparison.OrdinalIgnoreCase))
               ?? Preferred.GetValueOrDefault(wanted)
               ?? Languages.FirstOrDefault(l => l.StartsWith(wanted + "-", StringComparison.OrdinalIgnoreCase));
    }
}

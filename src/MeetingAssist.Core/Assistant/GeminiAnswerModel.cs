using Google.GenAI;
using GenerateContentConfig = Google.GenAI.Types.GenerateContentConfig;
using ThinkingConfig = Google.GenAI.Types.ThinkingConfig;
using ThinkingLevel = Google.GenAI.Types.ThinkingLevel;
using Microsoft.Extensions.AI;
using Serilog;

namespace MeetingAssist.Core.Assistant;

/// <summary>
/// Gemini through the official <c>Google.GenAI</c> SDK, consumed as
/// <see cref="IChatClient"/> (spec D17). Only what is particular to Gemini lives here: its
/// thinking levels and how it words its errors. Another provider is another class like this one.
/// </summary>
public sealed class GeminiAnswerModel : IAnswerModel, IDisposable
{
    private readonly Client? _client;
    private readonly IChatClient _chat;

    /// <summary>
    /// The thinking level currently being sent, or null to send no thinking config at all.
    /// Accepted levels are model-dependent — <c>gemini-3.7-flash</c> and <c>3.8-flash</c> reject
    /// <c>minimal</c> with "Request contains an invalid argument" — so a rejection steps this
    /// down rather than failing the Ask. See <see cref="NextAfterRejection"/>.
    /// </summary>
    private ThinkingLevel? _thinking;

    /// <summary>Thinking at the lowest level the model allows (spec FR-6.9).</summary>
    public GeminiAnswerModel(string apiKey, string modelId) : this(apiKey, modelId, ThinkingLevel.Minimal) { }

    /// <param name="thinkingLevel">Null sends no thinking config, leaving the model's default.</param>
    public GeminiAnswerModel(string apiKey, string modelId, ThinkingLevel? thinkingLevel)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("The Google Gemini key is empty.", nameof(apiKey));

        ModelId = modelId;
        _thinking = thinkingLevel;
        _client = new Client(apiKey: apiKey);
        _chat = _client.AsIChatClient(modelId);
    }

    /// <summary>
    /// Supplies the chat client directly instead of building one from a key, so the thinking-config
    /// recovery below can be exercised without a network. An injected client belongs to the
    /// caller and is not disposed here.
    /// </summary>
    public GeminiAnswerModel(IChatClient chat, string modelId) : this(chat, modelId, ThinkingLevel.Minimal) { }

    /// <inheritdoc cref="GeminiAnswerModel(IChatClient, string)"/>
    public GeminiAnswerModel(IChatClient chat, string modelId, ThinkingLevel? thinkingLevel)
    {
        ModelId = modelId;
        _thinking = thinkingLevel;
        _chat = chat;
    }

    public string ModelId { get; }

    /// <summary>The level sent on the next request, after any step-down; null when none is sent.</summary>
    public ThinkingLevel? Thinking => _thinking;

    public AssistUsage? LastUsage { get; private set; }

    /// <summary>
    /// Asks once. A thinking level the model refuses is not a failed answer: it is stepped down
    /// and the same question asked again, so the user never pays for the discovery with an Ask.
    /// </summary>
    public async IAsyncEnumerable<string> CompleteAsync(
        string system,
        string user,
        float temperature,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        List<ChatMessage> messages = [new(ChatRole.System, system), new(ChatRole.User, user)];

        while (true)
        {
            var asked = _thinking;
            await foreach (var chunk in StreamOnceAsync(messages, temperature, ct).ConfigureAwait(false))
                yield return chunk;

            if (Equals(asked, _thinking)) yield break;
        }
    }

    private async IAsyncEnumerable<string> StreamOnceAsync(
        List<ChatMessage> messages,
        float temperature,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var options = new ChatOptions
        {
            Temperature = temperature,
            // Room for the model's own reasoning, which counts against this; how long the notes are
            // is the prompt's business. At 512 a model that thought first was cut off mid-note.
            MaxOutputTokens = 2048
        };

        // Gemini 3.x models think by default, and for this workload that is pure loss:
        // measured at ~5.8 s to first token, with the reasoning tokens also consuming the
        // output budget so the answer came back truncated after five tokens. Five bullets
        // from a short transcript needs no deliberation.
        //
        // RawRepresentationFactory is Microsoft.Extensions.AI's escape hatch for
        // provider-specific settings, so this keeps IChatClient as the seam (spec D17)
        // instead of forcing a drop to the native client.
        //
        // Gemini 3 is controlled by thinkingLevel. The older thinkingBudget = 0 was rejected
        // outright by 3.5-flash-lite, so every new client paid one failed request before its
        // first answer. Accepted levels are still model-dependent, so a rejection is handled
        // below rather than being allowed to fail the Ask.
        var level = _thinking;
        if (level is not null)
        {
            options.RawRepresentationFactory = _ => new GenerateContentConfig
            {
                ThinkingConfig = new ThinkingConfig { ThinkingLevel = level }
            };
        }

        IAsyncEnumerator<ChatResponseUpdate> updates;
        try
        {
            updates = _chat.GetStreamingResponseAsync(messages, options, ct).GetAsyncEnumerator(ct);
        }
        catch (Exception ex) when (level is not null && IsInvalidArgument(ex))
        {
            StepDown(level.Value, ex);
            yield break;
        }

        await using (updates.ConfigureAwait(false))
        {
            while (true)
            {
                ChatResponseUpdate update;
                try
                {
                    if (!await updates.MoveNextAsync().ConfigureAwait(false)) break;
                    update = updates.Current;
                }
                catch (Exception ex) when (level is not null && IsInvalidArgument(ex))
                {
                    StepDown(level.Value, ex);
                    yield break;
                }

                foreach (var content in update.Contents)
                {
                    if (content is UsageContent usage)
                    {
                        LastUsage = new AssistUsage(
                            usage.Details.InputTokenCount,
                            usage.Details.OutputTokenCount,
                            usage.Details.TotalTokenCount);
                    }
                }

                if (!string.IsNullOrEmpty(update.Text)) yield return update.Text;
            }
        }
        yield break;
    }

    /// <summary>
    /// A rejected <c>minimal</c> steps to <c>low</c> before giving up on the config: dropping it
    /// would leave the model on its own default, which for 3.7 and 3.8 Flash is <c>medium</c> —
    /// the 2–6 s, truncated-answer behaviour this setting exists to prevent. Anything else that
    /// is rejected stops being sent. The new level holds for the instance's life, so only one
    /// Ask ever pays for the discovery.
    /// </summary>
    private void StepDown(ThinkingLevel rejected, Exception ex)
    {
        _thinking = NextAfterRejection(rejected);
        Log.Warning("{Model} rejected thinkingLevel={Rejected}; retrying with {Next}. {Message}",
            ModelId, rejected.Value, _thinking?.Value ?? "no thinking config", ex.Message);
    }

    // The cast matters: ThinkingLevel converts implicitly from string, so a bare null here
    // becomes a level holding null — sent as THINKING_LEVEL_UNSPECIFIED, not as no config.
    private static ThinkingLevel? NextAfterRejection(ThinkingLevel rejected) =>
        rejected.Equals(ThinkingLevel.Minimal) ? ThinkingLevel.Low : (ThinkingLevel?)null;

    private static bool IsInvalidArgument(Exception ex) =>
        ex.Message.Contains("invalid argument", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("INVALID_ARGUMENT", StringComparison.Ordinal)
        || ex.Message.Contains("thinking", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public string Explain(Exception error)
    {
        var message = error.Message;
        bool Says(params string[] words) => words.Any(w => message.Contains(w, StringComparison.OrdinalIgnoreCase));

        if (Says("API key not valid", "API_KEY_INVALID", "PERMISSION_DENIED")) return "refusing the key; check it on the Keys page";
        if (Says("quota", "RESOURCE_EXHAUSTED")) return "over this key's quota";
        if (Says("overloaded", "high demand", "UNAVAILABLE")) return "overloaded at Google";
        if (Says("not found", "NOT_FOUND")) return "not a model this key can use; check it on the Keys page";
        if (error is HttpRequestException or IOException) return "out of reach; check the network";
        return "failing (the log has the reason)";
    }

    public void Dispose()
    {
        // An injected chat client belongs to the caller; only the one built from a key here,
        // together with the Client that produced it, is ours to dispose.
        if (_client is null) return;
        _chat.Dispose();
        _client.Dispose();
    }
}

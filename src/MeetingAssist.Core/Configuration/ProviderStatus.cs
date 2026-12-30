namespace MeetingAssist.Core.Configuration;

/// <summary>
/// Outcome of testing a key before a meeting rather than during one (spec FR-10.5).
/// <paramref name="Detail"/> is safe to display and to log.
/// </summary>
public sealed record ProviderStatus(bool Ok, string Detail)
{
    /// <summary>A failure as one sentence that never contains the key.</summary>
    public static string Describe(Exception ex, string apiKey) => ex switch
    {
        OperationCanceledException => "Timed out — check the network",
        HttpRequestException => "Could not reach the provider",

        // An unrecognised failure means an unrecognised message, and a provider SDK that echoes
        // the argument it rejected would put the key straight into the log and the UI. Cheap
        // insurance against a case that is impossible to notice after the fact.
        _ => Scrub(ex.Message, apiKey)
    };

    private static string Scrub(string message, string apiKey)
    {
        var key = apiKey.Trim();
        return key.Length >= 8 ? message.Replace(key, "***") : message;
    }
}

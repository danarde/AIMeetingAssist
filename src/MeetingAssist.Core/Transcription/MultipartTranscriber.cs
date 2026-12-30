using System.Net.Http.Headers;

namespace MeetingAssist.Core.Transcription;

/// <summary>
/// A provider that takes the audio as a file in a form upload, as xAI, ElevenLabs and every
/// OpenAI-compatible service do.
/// </summary>
public abstract class MultipartTranscriber(string apiKey, string keyName, HttpClient? http, RateLimiter limiter)
    : HttpTranscriber(apiKey, keyName, http, limiter)
{
    /// <summary>Everything but the audio, which is added first as <c>file</c>.</summary>
    protected abstract void AddFields(MultipartFormDataContent form, TranscriptionOptions options);

    protected override HttpContent BuildContent(byte[] wav, TranscriptionOptions options)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "chunk.wav");
        AddFields(form, options);
        return form;
    }
}

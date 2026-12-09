using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Alusekis.Api.Labels;

/// <summary>
/// Asks a vision model served by Ollama on this computer (<c>POST /api/chat</c>). The image travels
/// as base64 and the answer is constrained to a JSON schema. Neither is logged or stored.
/// </summary>
public sealed class OllamaLabelRecognizer(
    HttpClient http,
    IOptions<LabelRecognitionOptions> options,
    ILogger<OllamaLabelRecognizer> logger) : ILabelRecognizer
{
    /// <summary>Far more than the three fields need.</summary>
    public const int MaxAnswerBytes = 64 * 1024;

    private static readonly JsonElement Schema = JsonDocument.Parse(
        """
        {
          "type": "object",
          "properties": {
            "name": { "type": ["string", "null"] },
            "volumeMl": { "type": ["integer", "null"] },
            "priceCents": { "type": ["integer", "null"] }
          },
          "required": ["name", "volumeMl", "priceCents"],
          "additionalProperties": false
        }
        """).RootElement;

    public async Task<LabelReading> RecognizeAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var body = new
        {
            model = settings.Model,
            stream = false,
            think = false,
            format = Schema,
            keep_alive = "10m", // loading the model again would eat most of the time limit
            // The label needs only three fields. Stop a model that keeps generating.
            options = new { temperature = 0, num_predict = 512 },
            messages = new object[]
            {
                new { role = "system", content = LabelPrompts.Find(settings.PromptVersion) },
                new { role = "user", content = "Read this label.", images = new[] { Convert.ToBase64String(jpeg.Span) } },
            },
        };

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            var url = new Uri(new Uri(settings.OllamaUrl), "/api/chat");
            using var response = await http.PostAsJsonAsync(url, body, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Ollama answered {Status} for model {Model}{Hint}",
                    (int)response.StatusCode,
                    settings.Model,
                    response.StatusCode == HttpStatusCode.NotFound ? " (is it pulled?)" : string.Empty);
                throw new LabelRecognitionException(LabelRecognitionFailure.Unavailable);
            }

            return Parse(await response.Content.ReadAsStringAsync(limit.Token));
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LabelRecognitionException(LabelRecognitionFailure.TimedOut, ex);
        }
        catch (HttpRequestException ex)
        {
            // Not running, connection refused, or an answer larger than the buffer.
            throw new LabelRecognitionException(
                ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded
                    ? LabelRecognitionFailure.BadAnswer
                    : LabelRecognitionFailure.Unavailable,
                ex);
        }
    }

    /// <summary>
    /// <c>message.content</c> must be a JSON object. A field of the wrong type counts as not
    /// recognized; the ranges are checked by <see cref="LabelSanitizer"/>.
    /// </summary>
    private static LabelReading Parse(string response)
    {
        try
        {
            using var outer = JsonDocument.Parse(response);
            var content = outer.RootElement.GetProperty("message").GetProperty("content").GetString();
            using var answer = JsonDocument.Parse(content ?? string.Empty);
            var root = answer.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new LabelRecognitionException(LabelRecognitionFailure.BadAnswer);
            }

            return new LabelReading(Text(root, "name"), Whole(root, "volumeMl"), Whole(root, "priceCents"));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // The exception may quote the answer, so it is not passed on to the log.
            throw new LabelRecognitionException(LabelRecognitionFailure.BadAnswer);
        }
    }

    private static string? Text(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? Whole(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;
}

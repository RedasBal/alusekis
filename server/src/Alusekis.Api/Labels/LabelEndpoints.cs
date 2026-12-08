using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Alusekis.Api.Labels;

/// <summary>
/// <c>POST /api/v1/labels/recognize</c> (FR-10, FR-11): a photo in, suggested form values out.
/// Nothing is stored: no database writes, and the photo is read straight into memory, so there is
/// never a temporary file to clean up.
/// </summary>
public static class LabelEndpoints
{
    public const string FieldName = "image";
    public const int MaxImageBytes = 5 * 1024 * 1024;

    /// <summary>The image plus the multipart framing around it.</summary>
    private const int MaxBodyBytes = MaxImageBytes + 64 * 1024;

    public static IServiceCollection AddAlusekisLabels(this IServiceCollection services, IConfiguration configuration)
    {
        if (string.Equals(configuration["LabelRecognition:Provider"], "Fake", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<ILabelRecognizer, FakeLabelRecognizer>();
        }
        else
        {
            services.AddSingleton<ILabelRecognizer, UnavailableLabelRecognizer>();
        }

        return services;
    }

    public static RouteGroupBuilder MapLabels(this RouteGroupBuilder v1)
    {
        v1.MapPost("/labels/recognize", Recognize).RequireAuthorization(Policies.User);
        return v1;
    }

    private static async Task<IResult> Recognize(
        HttpContext http,
        ILabelRecognizer recognizer,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var (content, refused) = await ReadImageAsync(http, ct);
        if (refused is not null)
        {
            return refused;
        }

        var prepared = ImagePreparer.Prepare(content!);
        switch (prepared.Problem)
        {
            case ImageProblem.UnsupportedType:
                return Error(http, StatusCodes.Status415UnsupportedMediaType, ErrorCodes.UnsupportedMediaType,
                    "Only JPEG and PNG images are accepted.");
            case ImageProblem.Broken:
                return Error(http, StatusCodes.Status422UnprocessableEntity, ErrorCodes.ImageInvalid,
                    "The image cannot be read.");
        }

        try
        {
            var reading = await recognizer.RecognizeAsync(prepared.Jpeg!, ct);
            return Results.Ok(LabelSanitizer.Clean(reading));
        }
        catch (LabelRecognitionException ex)
        {
            // Neither the image nor the model's answer is logged.
            loggers.CreateLogger("Alusekis.Labels")
                .LogWarning(ex, "Label recognition failed ({Failure}) for request {RequestId}",
                    ex.Failure, http.TraceIdentifier);
            return ex.Failure switch
            {
                LabelRecognitionFailure.TimedOut => Error(
                    http, StatusCodes.Status504GatewayTimeout, ErrorCodes.RecognitionTimeout,
                    "Recognition took too long."),
                LabelRecognitionFailure.BadAnswer => Error(
                    http, StatusCodes.Status502BadGateway, ErrorCodes.RecognitionFailed,
                    "The label could not be recognized."),
                _ => Error(
                    http, StatusCodes.Status503ServiceUnavailable, ErrorCodes.RecognitionUnavailable,
                    "Label recognition is not available."),
            };
        }
    }

    /// <summary>
    /// The bytes of the "image" part. The body is read directly, not through form binding, which
    /// would write larger files to disk.
    /// </summary>
    private static async Task<(byte[]? Content, IResult? Refused)> ReadImageAsync(HttpContext http, CancellationToken ct)
    {
        var request = http.Request;
        (byte[]?, IResult?) Refuse(int status, string code, string message) =>
            (null, Error(http, status, code, message));
        (byte[]?, IResult?) TooLarge() => Refuse(
            StatusCodes.Status413PayloadTooLarge, ErrorCodes.PayloadTooLarge, "The image must be at most 5 MB.");

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 and <= 70 } boundary)
        {
            return Refuse(StatusCodes.Status415UnsupportedMediaType, ErrorCodes.UnsupportedMediaType,
                "Send the image as multipart/form-data.");
        }

        if (request.ContentLength > MaxBodyBytes)
        {
            return TooLarge();
        }

        // Also stops a request that does not announce its length.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxBodyBytes;
        }

        try
        {
            var reader = new MultipartReader(boundary, request.Body);
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !HeaderUtilities.RemoveQuotes(disposition.Name).Equals(FieldName, StringComparison.Ordinal))
                {
                    continue;
                }

                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = await section.Body.ReadAsync(chunk, ct)) > 0)
                {
                    if (buffer.Length + read > MaxImageBytes)
                    {
                        return TooLarge();
                    }

                    buffer.Write(chunk, 0, read);
                }

                return (buffer.ToArray(), null);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException && ex is not BadHttpRequestException)
        {
            return Refuse(StatusCodes.Status400BadRequest, ErrorCodes.BadRequest, "The upload is malformed.");
        }

        return Refuse(StatusCodes.Status422UnprocessableEntity, ErrorCodes.ValidationFailed,
            $"The \"{FieldName}\" part is required.");
    }

    private static IResult Error(HttpContext http, int status, string code, string message) =>
        ErrorResponses.Result(http, status, code, message);
}

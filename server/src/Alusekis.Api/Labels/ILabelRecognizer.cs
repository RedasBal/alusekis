namespace Alusekis.Api.Labels;

/// <summary>What was read from a shelf label. A field that could not be read is null.</summary>
public sealed record LabelReading(string? Name, int? VolumeMl, int? PriceCents);

/// <summary>
/// Reads a shelf label or a package. The image is a JPEG already stripped of metadata and scaled
/// down. What comes back is untrusted: callers pass it through <see cref="LabelSanitizer"/>.
/// </summary>
public interface ILabelRecognizer
{
    /// <exception cref="LabelRecognitionException">The image could not be read.</exception>
    Task<LabelReading> RecognizeAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken);
}

public enum LabelRecognitionFailure
{
    /// <summary>The recognizer is not configured or cannot be reached.</summary>
    Unavailable,

    /// <summary>It answered with something that cannot be understood.</summary>
    BadAnswer,

    TimedOut,
}

public sealed class LabelRecognitionException(LabelRecognitionFailure failure, Exception? inner = null)
    : Exception($"Label recognition failed: {failure}.", inner)
{
    public LabelRecognitionFailure Failure { get; } = failure;
}

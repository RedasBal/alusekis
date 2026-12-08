namespace Alusekis.Api.Labels;

/// <summary>
/// Always reads the same values, without any model. Used only when configured on purpose
/// (<c>LabelRecognition:Provider = Fake</c>), for trying the app on a computer that cannot run one.
/// </summary>
public sealed class FakeLabelRecognizer : ILabelRecognizer
{
    public static readonly LabelReading Reading = new("Bandomasis alus", 500, 149);

    public Task<LabelReading> RecognizeAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken) =>
        Task.FromResult(Reading);
}

/// <summary>Used while no recognizer is configured.</summary>
public sealed class UnavailableLabelRecognizer : ILabelRecognizer
{
    public Task<LabelReading> RecognizeAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken) =>
        throw new LabelRecognitionException(LabelRecognitionFailure.Unavailable);
}

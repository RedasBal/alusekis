namespace Alusekis.Api.Domain;

/// <summary>Value ranges shared by validation and database check constraints.</summary>
public static class DomainLimits
{
    /// <summary>Prices are stored as whole euro cents.</summary>
    public const int MinPriceCents = 1;
    public const int MaxPriceCents = 50_000;

    /// <summary>Volumes are stored as whole millilitres.</summary>
    public const int MinVolumeMl = 1;
    public const int MaxVolumeMl = 50_000;

    /// <summary>Longest comment of a report, in characters.</summary>
    public const int MaxReportCommentLength = 500;

    /// <summary>Longest comment of a report decision, in characters (at least 1).</summary>
    public const int MaxDecisionCommentLength = 500;

    public const int MaxStoreNameLength = 150;
    public const int MaxStoreAddressLength = 250;
    public const int MaxBrandLength = 100;
}

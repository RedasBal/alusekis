namespace Alusekis.Api.Domain;

/// <summary>
/// The administrator's final decision on a report ("Sprendimas"). A report has at most one:
/// ReportId is unique.
/// </summary>
public class ReportDecision
{
    public long Id { get; set; }

    public long ReportId { get; set; }

    public Report Report { get; set; } = null!;

    /// <summary><see cref="ReportStatus.Confirmed"/> or <see cref="ReportStatus.Rejected"/>, never New.</summary>
    public ReportStatus Status { get; set; }

    /// <summary>1..<see cref="DomainLimits.MaxDecisionCommentLength"/> characters.</summary>
    public required string Comment { get; set; }

    /// <summary>Null after the administrator deleted their account.</summary>
    public long? AdminUserId { get; set; }

    public User? Admin { get; set; }

    public DateTime DecidedAt { get; set; }
}

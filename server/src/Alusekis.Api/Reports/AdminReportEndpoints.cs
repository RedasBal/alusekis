using System.Text.Json;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Data;
using Alusekis.Api.Domain;
using Alusekis.Api.Prices;
using Alusekis.Api.Stores;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Reports;

/// <param name="Status">"Confirmed" (the price is wrong) or "Rejected".</param>
/// <param name="Comment">Required, 1-500 characters after trimming.</param>
/// <param name="Version">The report's version as the administrator saw it.</param>
public sealed record DecideReportRequest(string? Status, string? Comment, long? Version);

public sealed record ReportedPriceDto(long PriceEntryId, int PriceCents, DateTime ObservedAt, PriceStatus Status);

public sealed record ReportedProductDto(long Id, string Name, string? Brand, int VolumeMl);

public sealed record ReportDecisionDto(ReportStatus Status, string Comment, long? AdminUserId, DateTime DecidedAt);

/// <summary>
/// A report as an administrator sees it. <paramref name="Version"/> is sent back with the decision.
/// Nothing about the reporter is included.
/// </summary>
public sealed record AdminReportDto(
    long Id,
    ReportStatus Status,
    ReportReason Reason,
    string? Comment,
    DateTime SubmittedAt,
    long Version,
    ReportedPriceDto Price,
    ReportedProductDto Product,
    StoreSummaryDto Store,
    ReportDecisionDto? Decision);

public sealed record AdminReportsResponse(IReadOnlyList<AdminReportDto> Items, int Total, int Page, int PageSize);

/// <summary><c>/api/v1/admin/reports</c>; mapped inside the admin group, which holds the policy.</summary>
public static class AdminReportEndpoints
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxPage = 100_000;

    public static RouteGroupBuilder MapAdminReports(this RouteGroupBuilder admin)
    {
        admin.MapGet("/reports", List);
        admin.MapGet("/reports/{reportId:long}", Get);
        admin.MapPost("/reports/{reportId:long}/decision", Decide);
        return admin;
    }

    private static async Task<IResult> List(
        HttpContext http,
        AppDbContext db,
        string? status,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        ReportStatus? filter = null;
        if (status is not null)
        {
            if (!TryParseStatus(status, out var parsed))
            {
                return Invalid(http, "status must be one of: " + string.Join(", ", Enum.GetNames<ReportStatus>()) + ".");
            }

            filter = parsed;
        }

        var pageNumber = page ?? 1;
        var size = pageSize ?? DefaultPageSize;
        if (pageNumber is < 1 or > MaxPage || size is < 1 or > MaxPageSize)
        {
            return Invalid(http, $"page must be 1-{MaxPage} and pageSize 1-{MaxPageSize}.");
        }

        var reports = db.Reports.AsNoTracking();
        if (filter is { } wanted)
        {
            reports = reports.Where(r => r.Status == wanted); // IX_Reports_Status_SubmittedAt
        }

        var total = await reports.CountAsync(ct);
        var items = await Project(reports
                .OrderByDescending(r => r.SubmittedAt)
                .ThenByDescending(r => r.Id)
                .Skip((pageNumber - 1) * size)
                .Take(size))
            .ToListAsync(ct);

        return Results.Ok(new AdminReportsResponse(items, total, pageNumber, size));
    }

    private static async Task<IResult> Get(long reportId, HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var report = await Project(db.Reports.AsNoTracking().Where(r => r.Id == reportId)).FirstOrDefaultAsync(ct);

        return report is null
            ? ErrorResponses.Result(http, StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Report not found.")
            : Results.Ok(report);
    }

    /// <summary>
    /// The one final decision on a report. Report, decision, price status and audit entry are
    /// stored in one transaction. Confirming marks the price entry as wrong
    /// (<see cref="PriceStatus.Rejected"/>), so every "valid price" query skips it; the row itself
    /// stays. Rejecting leaves the price as it is.
    /// </summary>
    private static async Task<IResult> Decide(
        long reportId,
        DecideReportRequest request,
        HttpContext http,
        AppDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        // ---- input (nothing is written when it is wrong) ----
        if (request.Status is null
            || !TryParseStatus(request.Status, out var outcome)
            || outcome == ReportStatus.New)
        {
            return Invalid(http, $"status must be {ReportStatus.Confirmed} or {ReportStatus.Rejected}.");
        }

        var comment = request.Comment?.Trim();
        if (string.IsNullOrEmpty(comment) || comment.Length > DomainLimits.MaxDecisionCommentLength)
        {
            return Invalid(http, $"comment is required (1-{DomainLimits.MaxDecisionCommentLength} characters).");
        }

        if (request.Version is not { } version)
        {
            return Invalid(http, "version is required.");
        }

        var adminId = http.User.GetUserId();
        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var report = await db.Reports.Include(r => r.PriceEntry).FirstOrDefaultAsync(r => r.Id == reportId, ct);
        if (report is null)
        {
            return ErrorResponses.Result(
                http, StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Report not found.");
        }

        if (report.Version != version || report.Status != ReportStatus.New)
        {
            return Changed(http);
        }

        report.Status = outcome;
        report.ResolvedAt = now;
        report.ResolvedByUserId = adminId;
        report.Version++; // the concurrency token: a parallel decision on the old version fails

        if (outcome == ReportStatus.Confirmed)
        {
            report.PriceEntry.Status = PriceStatus.Rejected; // the only column that may change
        }

        db.ReportDecisions.Add(new ReportDecision
        {
            ReportId = report.Id,
            Status = outcome,
            Comment = comment,
            AdminUserId = adminId,
            DecidedAt = now,
        });
        db.AuditEntries.Add(new AuditEntry
        {
            ActorUserId = adminId,
            Action = outcome == ReportStatus.Confirmed ? AuditActions.ReportConfirmed : AuditActions.ReportRejected,
            EntityType = nameof(Report),
            EntityId = report.Id,
            DetailsJson = JsonSerializer.Serialize(new { priceEntryId = report.PriceEntryId }),
            CreatedAt = now,
        });

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex is DbUpdateConcurrencyException || PriceEndpoints.IsUniqueViolation(ex))
        {
            return Changed(http); // someone else decided first; disposing the transaction rolls back
        }

        var updated = await Project(db.Reports.AsNoTracking().Where(r => r.Id == reportId)).FirstAsync(ct);
        return Results.Ok(updated);
    }

    private static IResult Changed(HttpContext http) =>
        ErrorResponses.Result(
            http,
            StatusCodes.Status409Conflict,
            ErrorCodes.ReportChanged,
            "The report has changed or is already decided. Reload it.");

    /// <summary>One SQL statement: no per-report round trips.</summary>
    private static IQueryable<AdminReportDto> Project(IQueryable<Report> reports) =>
        reports.Select(r => new AdminReportDto(
            r.Id,
            r.Status,
            r.Reason,
            r.Comment,
            r.SubmittedAt,
            r.Version,
            new ReportedPriceDto(
                r.PriceEntry.Id, r.PriceEntry.PriceCents, r.PriceEntry.ObservedAt, r.PriceEntry.Status),
            new ReportedProductDto(
                r.PriceEntry.Product.Id,
                r.PriceEntry.Product.Name,
                r.PriceEntry.Product.Brand,
                r.PriceEntry.Product.VolumeMl),
            new StoreSummaryDto(r.PriceEntry.Store.Id, r.PriceEntry.Store.Name, r.PriceEntry.Store.Address),
            r.Decision == null
                ? null
                : new ReportDecisionDto(
                    r.Decision.Status, r.Decision.Comment, r.Decision.AdminUserId, r.Decision.DecidedAt)));

    /// <summary>Names of <see cref="ReportStatus"/> only; a number is not a status.</summary>
    private static bool TryParseStatus(string text, out ReportStatus status)
    {
        status = default;
        var name = text.Trim();
        return name.Length > 0
            && char.IsAsciiLetter(name[0])
            && Enum.TryParse(name, ignoreCase: true, out status)
            && Enum.IsDefined(status)
            && !name.Contains(',');
    }

    private static IResult Invalid(HttpContext http, string message) =>
        ErrorResponses.Result(http, StatusCodes.Status422UnprocessableEntity, ErrorCodes.ValidationFailed, message);
}

using System.Text.Json;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Data;
using Alusekis.Api.Domain;
using Alusekis.Api.Prices;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Admin;

/// <param name="SourceId">The duplicate: it is archived and its prices move away.</param>
/// <param name="TargetId">The object that stays.</param>
/// <param name="SourceVersion">The versions the administrator saw.</param>
public sealed record MergeRequest(long? SourceId, long? TargetId, long? SourceVersion, long? TargetVersion);

public sealed record MergeSideDto(long Id, string Title, long Version);

/// <param name="PriceCount">How many price entries would move.</param>
public sealed record MergePreviewDto(MergeSideDto Source, MergeSideDto Target, int PriceCount);

public sealed record MergeResultDto(long SourceId, long TargetId, int MovedPrices);

/// <summary>
/// Merging duplicate products and stores (FR-14); mapped inside the admin group, which holds the
/// policy. Everything happens in one transaction: the merge record, the moved prices, the archived
/// source and the audit entry. Reports point at price entries, so they move along by themselves.
/// </summary>
public static class MergeEndpoints
{
    public static RouteGroupBuilder MapAdminMerges(this RouteGroupBuilder admin)
    {
        Map(admin, "/products", Products);
        Map(admin, "/stores", Stores);
        return admin;
    }

    /// <summary>One side of a merge. <paramref name="VolumeMl"/> is null for stores.</summary>
    private sealed record Side(long Id, string Title, long Version, bool Archived, int? VolumeMl);

    /// <summary>What differs between merging products and merging stores.</summary>
    private sealed record Kind(
        string EntityType,
        string AuditAction,
        string ArchivedCode,
        Func<AppDbContext, long, CancellationToken, Task<Side?>> LoadAsync,
        Func<AppDbContext, long, IQueryable<PriceEntry>> PricesOf,
        Func<AppDbContext, long, long, CancellationToken, Task<int>> MovePricesAsync,
        Func<AppDbContext, long, DateTime, CancellationToken, Task> ArchiveAsync);

    private static readonly Kind Products = new(
        nameof(Product),
        AuditActions.ProductMerged,
        ErrorCodes.ProductArchived,
        async (db, id, ct) => await db.Products.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new Side(p.Id, p.Name + ", " + p.VolumeMl + " ml", p.Version, p.ArchivedAt != null, p.VolumeMl))
            .FirstOrDefaultAsync(ct),
        (db, id) => db.PriceEntries.Where(e => e.ProductId == id),
        (db, source, target, ct) => db.PriceEntries.Where(e => e.ProductId == source)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ProductId, target), ct),
        async (db, id, now, ct) =>
        {
            var product = await db.Products.SingleAsync(p => p.Id == id, ct);
            product.ArchivedAt ??= now;
            product.Version++;
        });

    private static readonly Kind Stores = new(
        nameof(Store),
        AuditActions.StoreMerged,
        ErrorCodes.StoreArchived,
        async (db, id, ct) => await db.Stores.AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => new Side(s.Id, s.Name + ", " + s.Address + ", " + s.City.Name, s.Version, s.ArchivedAt != null, null))
            .FirstOrDefaultAsync(ct),
        (db, id) => db.PriceEntries.Where(e => e.StoreId == id),
        (db, source, target, ct) => db.PriceEntries.Where(e => e.StoreId == source)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.StoreId, target), ct),
        async (db, id, now, ct) =>
        {
            var store = await db.Stores.SingleAsync(s => s.Id == id, ct);
            store.ArchivedAt ??= now;
            store.Version++;
        });

    private static void Map(RouteGroupBuilder admin, string path, Kind kind)
    {
        admin.MapGet(
            path + "/merge-preview",
            (long? sourceId, long? targetId, HttpContext http, AppDbContext db, CancellationToken ct) =>
                PreviewAsync(kind, sourceId, targetId, http, db, ct));
        admin.MapPost(
            path + "/merge",
            (MergeRequest request, HttpContext http, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
                MergeAsync(kind, request, http, db, clock, ct));
    }

    private static async Task<IResult> PreviewAsync(
        Kind kind, long? sourceId, long? targetId, HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var (source, target, refused) = await CheckAsync(kind, sourceId, targetId, http, db, ct);
        if (refused is not null)
        {
            return refused;
        }

        var count = await kind.PricesOf(db, source!.Id).CountAsync(ct);
        return Results.Ok(new MergePreviewDto(ToDto(source), ToDto(target!), count));
    }

    private static async Task<IResult> MergeAsync(
        Kind kind,
        MergeRequest request,
        HttpContext http,
        AppDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (request.SourceVersion is not { } sourceVersion || request.TargetVersion is not { } targetVersion)
        {
            return Error(http, StatusCodes.Status422UnprocessableEntity, ErrorCodes.ValidationFailed,
                "sourceVersion and targetVersion are required.");
        }

        // Leaving without CommitAsync (early return or exception) rolls everything back.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var (source, target, refused) = await CheckAsync(kind, request.SourceId, request.TargetId, http, db, ct);
        if (refused is not null)
        {
            return refused;
        }

        if (source!.Version != sourceVersion || target!.Version != targetVersion)
        {
            return VersionConflict(http);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var merge = new CatalogMerge
        {
            EntityType = kind.EntityType,
            SourceId = source.Id,
            TargetId = target.Id,
            MovedPrices = await kind.PricesOf(db, source.Id).CountAsync(ct),
            MergedAt = now,
        };
        db.CatalogMerges.Add(merge);

        try
        {
            // First the record: the database lets prices move only along a recorded merge.
            await db.SaveChangesAsync(ct);
            await kind.MovePricesAsync(db, source.Id, target.Id, ct);
            await kind.ArchiveAsync(db, source.Id, now, ct);
            db.AuditEntries.Add(new AuditEntry
            {
                ActorUserId = http.User.GetUserId(),
                Action = kind.AuditAction,
                EntityType = kind.EntityType,
                EntityId = source.Id,
                DetailsJson = JsonSerializer.Serialize(new
                {
                    targetId = target.Id,
                    source = source.Title,
                    target = target.Title,
                    movedPrices = merge.MovedPrices,
                }),
                CreatedAt = now,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VersionConflict(http);
        }
        catch (DbUpdateException ex) when (PriceEndpoints.IsUniqueViolation(ex))
        {
            return AlreadyMerged(http);
        }

        return Results.Ok(new MergeResultDto(source.Id, target.Id, merge.MovedPrices));
    }

    /// <summary>
    /// Everything that could make the merge impossible, checked before anything is moved. Price
    /// entries have no unique key over product and store, so moving them cannot collide.
    /// </summary>
    private static async Task<(Side? Source, Side? Target, IResult? Refused)> CheckAsync(
        Kind kind, long? sourceId, long? targetId, HttpContext http, AppDbContext db, CancellationToken ct)
    {
        (Side?, Side?, IResult?) Refuse(int status, string code, string message) =>
            (null, null, Error(http, status, code, message));

        if (sourceId is not { } from || targetId is not { } to)
        {
            return Refuse(StatusCodes.Status422UnprocessableEntity, ErrorCodes.ValidationFailed,
                "sourceId and targetId are required.");
        }

        if (from == to)
        {
            return Refuse(StatusCodes.Status422UnprocessableEntity, ErrorCodes.MergeSameObject,
                "The source and the target must be different.");
        }

        var source = await kind.LoadAsync(db, from, ct);
        var target = await kind.LoadAsync(db, to, ct);
        if (source is null || target is null)
        {
            return Refuse(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"{kind.EntityType} not found.");
        }

        if (await db.CatalogMerges.AnyAsync(m => m.EntityType == kind.EntityType && m.SourceId == from, ct))
        {
            return (null, null, AlreadyMerged(http));
        }

        // An archived source is fine (its history still needs a home); an archived target is not.
        if (target.Archived)
        {
            return Refuse(StatusCodes.Status409Conflict, kind.ArchivedCode, "The target is archived.");
        }

        if (source.VolumeMl != target.VolumeMl)
        {
            return Refuse(StatusCodes.Status409Conflict, ErrorCodes.MergeVolumeMismatch,
                "Products of different volumes cannot be merged.");
        }

        return (source, target, null);
    }

    private static MergeSideDto ToDto(Side side) => new(side.Id, side.Title, side.Version);

    private static IResult AlreadyMerged(HttpContext http) =>
        Error(http, StatusCodes.Status409Conflict, ErrorCodes.AlreadyMerged, "The source has already been merged.");

    private static IResult VersionConflict(HttpContext http) =>
        Error(http, StatusCodes.Status409Conflict, ErrorCodes.VersionConflict,
            "One of the objects has been changed by someone else. Reload and choose again.");

    private static IResult Error(HttpContext http, int status, string code, string message) =>
        ErrorResponses.Result(http, status, code, message);
}

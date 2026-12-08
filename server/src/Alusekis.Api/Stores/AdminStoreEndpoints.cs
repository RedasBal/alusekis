using System.Text.Json;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Data;
using Alusekis.Api.Domain;
using Alusekis.Api.Prices;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Stores;

/// <param name="Version">Required when editing: the version the administrator saw.</param>
public sealed record SaveStoreRequest(
    string? Name,
    string? Address,
    long? CityId,
    double? Latitude,
    double? Longitude,
    long? Version);

public sealed record ArchiveRequest(long? Version);

public sealed record AdminStoreDto(
    long Id,
    string Name,
    string Address,
    CityDto City,
    double? Latitude,
    double? Longitude,
    long Version,
    DateTime? ArchivedAt);

public sealed record AdminStoresResponse(IReadOnlyList<AdminStoreDto> Items, int Total, int Page, int PageSize);

/// <summary>
/// <c>/api/v1/admin/stores</c>; mapped inside the admin group, which holds the policy.
/// Every change and its audit entry are stored in one transaction.
/// </summary>
public static class AdminStoreEndpoints
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxPage = 100_000;
    public const int MaxQueryLength = 100;

    public static RouteGroupBuilder MapAdminStores(this RouteGroupBuilder admin)
    {
        admin.MapGet("/stores", List);
        admin.MapGet("/stores/{storeId:long}", Get);
        admin.MapPost("/stores", Create);
        admin.MapPut("/stores/{storeId:long}", Update);
        admin.MapPost("/stores/{storeId:long}/archive", Archive);
        return admin;
    }

    /// <summary>
    /// <paramref name="q"/> matches part of the name, address or city, ignoring case and
    /// diacritics. The catalog is small, so it is filtered in memory.
    /// </summary>
    private static async Task<IResult> List(
        HttpContext http,
        AppDbContext db,
        string? q,
        bool? includeArchived,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        var pageNumber = page ?? 1;
        var size = pageSize ?? DefaultPageSize;
        if (pageNumber is < 1 or > MaxPage || size is < 1 or > MaxPageSize || q?.Length > MaxQueryLength)
        {
            return Error(http, StatusCodes.Status422UnprocessableEntity, ErrorCodes.ValidationFailed,
                $"page must be 1-{MaxPage}, pageSize 1-{MaxPageSize}, q at most {MaxQueryLength} characters.");
        }

        var stores = db.Stores.AsNoTracking();
        if (includeArchived != true)
        {
            stores = stores.Where(s => s.ArchivedAt == null);
        }

        var all = await stores.Include(s => s.City).ToListAsync(ct);
        var query = TextNormalizer.NormalizeName(q ?? string.Empty);
        var matches = all
            .Where(s => query.Length == 0
                || TextNormalizer.NormalizeName($"{s.Name} {s.Address} {s.City.Name}")
                    .Contains(query, StringComparison.Ordinal))
            .OrderBy(s => TextNormalizer.NormalizeName(s.Name), StringComparer.Ordinal)
            .ThenBy(s => s.Address, StringComparer.Ordinal)
            .ThenBy(s => s.Id)
            .ToList();

        var items = matches.Skip((pageNumber - 1) * size).Take(size).Select(ToDto).ToList();
        return Results.Ok(new AdminStoresResponse(items, matches.Count, pageNumber, size));
    }

    private static async Task<IResult> Get(long storeId, HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var store = await db.Stores.AsNoTracking().Include(s => s.City).FirstOrDefaultAsync(s => s.Id == storeId, ct);
        return store is null ? NotFound(http) : Results.Ok(ToDto(store));
    }

    private static async Task<IResult> Create(
        SaveStoreRequest request,
        HttpContext http,
        AppDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (Validate(http, request, out var input) is { } invalid)
        {
            return invalid;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var city = await db.Cities.FirstOrDefaultAsync(c => c.Id == input.CityId, ct);
        if (city is null)
        {
            return CityInvalid(http);
        }

        if (await ExistsAsync(db, input, exceptId: null, ct))
        {
            return Exists(http);
        }

        var store = new Store { Name = input.Name, Address = input.Address, City = city, CreatedAt = now };
        Apply(store, input);
        db.Stores.Add(store);

        try
        {
            await db.SaveChangesAsync(ct); // to get the id; not committed yet
            db.AuditEntries.Add(Audit(http, AuditActions.StoreCreated, store, now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (PriceEndpoints.IsUniqueViolation(ex))
        {
            return Exists(http);
        }

        return Results.Json(ToDto(store), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Update(
        long storeId,
        SaveStoreRequest request,
        HttpContext http,
        AppDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (Validate(http, request, out var input) is { } invalid)
        {
            return invalid;
        }

        if (request.Version is not { } version)
        {
            return VersionRequired(http);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var store = await db.Stores.Include(s => s.City).FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (CheckChangeable(http, store, version) is { } refused)
        {
            return refused;
        }

        var city = await db.Cities.FirstOrDefaultAsync(c => c.Id == input.CityId, ct);
        if (city is null)
        {
            return CityInvalid(http);
        }

        if (await ExistsAsync(db, input, storeId, ct))
        {
            return Exists(http);
        }

        store!.City = city;
        Apply(store, input);
        return await SaveChangeAsync(
            http, db, transaction, store, AuditActions.StoreUpdated, clock.GetUtcNow().UtcDateTime, ct);
    }

    private static async Task<IResult> Archive(
        long storeId,
        ArchiveRequest request,
        HttpContext http,
        AppDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (request.Version is not { } version)
        {
            return VersionRequired(http);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var store = await db.Stores.Include(s => s.City).FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (CheckChangeable(http, store, version) is { } refused)
        {
            return refused;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        store!.ArchivedAt = now;
        return await SaveChangeAsync(http, db, transaction, store, AuditActions.StoreArchived, now, ct);
    }

    // ---------- shared ----------

    private sealed record StoreInput(string Name, string Address, long CityId, double Latitude, double Longitude);

    /// <summary>The first wrong field as its own error code, so the form can mark it.</summary>
    private static IResult? Validate(HttpContext http, SaveStoreRequest request, out StoreInput input)
    {
        input = null!;
        IResult Wrong(string code, string message) =>
            Error(http, StatusCodes.Status422UnprocessableEntity, code, message);

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length > DomainLimits.MaxStoreNameLength || TextNormalizer.NormalizeName(name).Length == 0)
        {
            return Wrong(ErrorCodes.NameInvalid, $"name is required (1-{DomainLimits.MaxStoreNameLength} characters).");
        }

        var address = request.Address?.Trim() ?? string.Empty;
        if (address.Length > DomainLimits.MaxStoreAddressLength || TextNormalizer.NormalizeName(address).Length == 0)
        {
            return Wrong(
                ErrorCodes.AddressInvalid,
                $"address is required (1-{DomainLimits.MaxStoreAddressLength} characters).");
        }

        if (request.CityId is not { } cityId)
        {
            return CityInvalid(http);
        }

        if (request.Latitude is not { } latitude || !double.IsFinite(latitude) || latitude is < -90 or > 90)
        {
            return Wrong(ErrorCodes.LatitudeInvalid, "latitude is required, between -90 and 90.");
        }

        if (request.Longitude is not { } longitude || !double.IsFinite(longitude) || longitude is < -180 or > 180)
        {
            return Wrong(ErrorCodes.LongitudeInvalid, "longitude is required, between -180 and 180.");
        }

        input = new StoreInput(name, address, cityId, latitude, longitude);
        return null;
    }

    private static void Apply(Store store, StoreInput input)
    {
        store.Name = input.Name;
        store.Address = input.Address;
        store.CityId = input.CityId;
        store.Latitude = input.Latitude;
        store.Longitude = input.Longitude;
    }

    /// <summary>Same city, name and address, ignoring case and diacritics. Archived stores count too.</summary>
    private static async Task<bool> ExistsAsync(AppDbContext db, StoreInput input, long? exceptId, CancellationToken ct)
    {
        var inCity = await db.Stores.AsNoTracking()
            .Where(s => s.CityId == input.CityId && s.Id != exceptId)
            .Select(s => new { s.Name, s.Address })
            .ToListAsync(ct);
        var name = TextNormalizer.NormalizeName(input.Name);
        var address = TextNormalizer.NormalizeName(input.Address);
        return inCity.Any(s =>
            TextNormalizer.NormalizeName(s.Name) == name && TextNormalizer.NormalizeName(s.Address) == address);
    }

    private static IResult? CheckChangeable(HttpContext http, Store? store, long version)
    {
        if (store is null)
        {
            return NotFound(http);
        }

        if (store.Version != version)
        {
            return VersionConflict(http);
        }

        return store.ArchivedAt is null
            ? null
            : Error(http, StatusCodes.Status409Conflict, ErrorCodes.StoreArchived, "The store is archived.");
    }

    private static async Task<IResult> SaveChangeAsync(
        HttpContext http,
        AppDbContext db,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        Store store,
        string action,
        DateTime now,
        CancellationToken ct)
    {
        store.Version++;
        db.AuditEntries.Add(Audit(http, action, store, now));
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VersionConflict(http);
        }
        catch (DbUpdateException ex) when (PriceEndpoints.IsUniqueViolation(ex))
        {
            return Exists(http);
        }

        return Results.Ok(ToDto(store));
    }

    private static AuditEntry Audit(HttpContext http, string action, Store store, DateTime now) => new()
    {
        ActorUserId = http.User.GetUserId(),
        Action = action,
        EntityType = nameof(Store),
        EntityId = store.Id,
        DetailsJson = JsonSerializer.Serialize(new
        {
            name = store.Name,
            address = store.Address,
            cityId = store.CityId,
            latitude = store.Latitude,
            longitude = store.Longitude,
        }),
        CreatedAt = now,
    };

    private static AdminStoreDto ToDto(Store store) => new(
        store.Id,
        store.Name,
        store.Address,
        new CityDto(store.City.Id, store.City.Name),
        store.Latitude,
        store.Longitude,
        store.Version,
        store.ArchivedAt);

    private static IResult NotFound(HttpContext http) =>
        Error(http, StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Store not found.");

    private static IResult CityInvalid(HttpContext http) =>
        Error(http, StatusCodes.Status422UnprocessableEntity, ErrorCodes.CityInvalid, "cityId must be an existing city.");

    private static IResult Exists(HttpContext http) =>
        Error(http, StatusCodes.Status409Conflict, ErrorCodes.StoreExists,
            "A store with this name and address already exists in the city.");

    private static IResult VersionRequired(HttpContext http) =>
        Error(http, StatusCodes.Status422UnprocessableEntity, ErrorCodes.ValidationFailed, "version is required.");

    private static IResult VersionConflict(HttpContext http) =>
        Error(http, StatusCodes.Status409Conflict, ErrorCodes.VersionConflict,
            "The store has been changed by someone else. Reload it.");

    private static IResult Error(HttpContext http, int status, string code, string message) =>
        ErrorResponses.Result(http, status, code, message);
}

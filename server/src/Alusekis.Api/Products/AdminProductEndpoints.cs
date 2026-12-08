using System.Text.Json;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Data;
using Alusekis.Api.Domain;
using Alusekis.Api.Prices;
using Alusekis.Api.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Alusekis.Api.Products;

/// <param name="Brand">Optional.</param>
/// <param name="Version">Required when editing: the version the administrator saw.</param>
public sealed record SaveProductRequest(string? Name, string? Brand, int? VolumeMl, long? Version);

public sealed record AdminProductDto(
    long Id,
    string Name,
    string? Brand,
    int VolumeMl,
    long Version,
    DateTime? ArchivedAt);

public sealed record AdminProductsResponse(IReadOnlyList<AdminProductDto> Items, int Total, int Page, int PageSize);

/// <summary>
/// <c>/api/v1/admin/products</c>; mapped inside the admin group, which holds the policy.
/// Every change and its audit entry are stored in one transaction.
/// </summary>
public static class AdminProductEndpoints
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxPage = 100_000;
    public const int MaxQueryLength = 100;

    public static RouteGroupBuilder MapAdminProducts(this RouteGroupBuilder admin)
    {
        admin.MapGet("/products", List);
        admin.MapGet("/products/{productId:long}", Get);
        admin.MapPost("/products", Create);
        admin.MapPut("/products/{productId:long}", Update);
        admin.MapPost("/products/{productId:long}/archive", Archive);
        return admin;
    }

    /// <summary><paramref name="q"/> matches part of the name, ignoring case and diacritics.</summary>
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

        var products = db.Products.AsNoTracking();
        if (includeArchived != true)
        {
            products = products.Where(p => p.ArchivedAt == null);
        }

        var query = TextNormalizer.NormalizeName(q ?? string.Empty);
        if (query.Length > 0)
        {
            products = products.Where(p => p.NormalizedName.Contains(query));
        }

        var total = await products.CountAsync(ct);
        var items = await products
            .OrderBy(p => p.NormalizedName)
            .ThenBy(p => p.VolumeMl)
            .ThenBy(p => p.Id)
            .Skip((pageNumber - 1) * size)
            .Take(size)
            .Select(p => new AdminProductDto(p.Id, p.Name, p.Brand, p.VolumeMl, p.Version, p.ArchivedAt))
            .ToListAsync(ct);

        return Results.Ok(new AdminProductsResponse(items, total, pageNumber, size));
    }

    private static async Task<IResult> Get(long productId, HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, ct);
        return product is null ? NotFound(http) : Results.Ok(ToDto(product));
    }

    private static async Task<IResult> Create(
        SaveProductRequest request,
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

        if (await ExistsAsync(db, input, exceptId: null, ct))
        {
            return Exists(http);
        }

        var product = new Product
        {
            Name = input.Name,
            NormalizedName = input.NormalizedName,
            Brand = input.Brand,
            VolumeMl = input.VolumeMl,
            CreatedByUserId = http.User.GetUserId(),
            CreatedAt = now,
        };
        db.Products.Add(product);

        try
        {
            await db.SaveChangesAsync(ct); // to get the id; not committed yet
            db.AuditEntries.Add(Audit(http, AuditActions.ProductCreated, product, now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (PriceEndpoints.IsUniqueViolation(ex))
        {
            return Exists(http);
        }

        return Results.Json(ToDto(product), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Update(
        long productId,
        SaveProductRequest request,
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
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (CheckChangeable(http, product, version) is { } refused)
        {
            return refused;
        }

        if (await ExistsAsync(db, input, productId, ct))
        {
            return Exists(http);
        }

        product!.Name = input.Name;
        product.NormalizedName = input.NormalizedName;
        product.Brand = input.Brand;
        product.VolumeMl = input.VolumeMl;
        return await SaveChangeAsync(
            http, db, transaction, product, AuditActions.ProductUpdated, clock.GetUtcNow().UtcDateTime, ct);
    }

    private static async Task<IResult> Archive(
        long productId,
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
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (CheckChangeable(http, product, version) is { } refused)
        {
            return refused;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        product!.ArchivedAt = now;
        return await SaveChangeAsync(http, db, transaction, product, AuditActions.ProductArchived, now, ct);
    }

    // ---------- shared ----------

    private sealed record ProductInput(string Name, string NormalizedName, string? Brand, int VolumeMl);

    /// <summary>The first wrong field as its own error code, so the form can mark it.</summary>
    private static IResult? Validate(HttpContext http, SaveProductRequest request, out ProductInput input)
    {
        input = null!;
        IResult Wrong(string code, string message) =>
            Error(http, StatusCodes.Status422UnprocessableEntity, code, message);

        var name = request.Name?.Trim() ?? string.Empty;
        var normalizedName = TextNormalizer.NormalizeName(name);
        if (name.Length is < ProductCreation.MinNameLength or > ProductCreation.MaxNameLength
            || normalizedName.Length == 0)
        {
            return Wrong(ErrorCodes.NameInvalid,
                $"name must be {ProductCreation.MinNameLength}-{ProductCreation.MaxNameLength} characters long.");
        }

        var brand = request.Brand?.Trim();
        if (brand?.Length > DomainLimits.MaxBrandLength)
        {
            return Wrong(ErrorCodes.BrandInvalid, $"brand must be at most {DomainLimits.MaxBrandLength} characters.");
        }

        if (request.VolumeMl is not { } volumeMl
            || volumeMl is < DomainLimits.MinVolumeMl or > DomainLimits.MaxVolumeMl)
        {
            return Wrong(ErrorCodes.VolumeInvalid,
                $"volumeMl must be {DomainLimits.MinVolumeMl}-{DomainLimits.MaxVolumeMl}.");
        }

        input = new ProductInput(name, normalizedName, string.IsNullOrEmpty(brand) ? null : brand, volumeMl);
        return null;
    }

    /// <summary>Same normalized name and volume. Archived products count too.</summary>
    private static Task<bool> ExistsAsync(AppDbContext db, ProductInput input, long? exceptId, CancellationToken ct) =>
        db.Products.AnyAsync(
            p => p.NormalizedName == input.NormalizedName && p.VolumeMl == input.VolumeMl && p.Id != exceptId, ct);

    private static IResult? CheckChangeable(HttpContext http, Product? product, long version)
    {
        if (product is null)
        {
            return NotFound(http);
        }

        if (product.Version != version)
        {
            return VersionConflict(http);
        }

        return product.ArchivedAt is null
            ? null
            : Error(http, StatusCodes.Status409Conflict, ErrorCodes.ProductArchived, "The product is archived.");
    }

    private static async Task<IResult> SaveChangeAsync(
        HttpContext http,
        AppDbContext db,
        IDbContextTransaction transaction,
        Product product,
        string action,
        DateTime now,
        CancellationToken ct)
    {
        product.Version++;
        db.AuditEntries.Add(Audit(http, action, product, now));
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

        return Results.Ok(ToDto(product));
    }

    private static AuditEntry Audit(HttpContext http, string action, Product product, DateTime now) => new()
    {
        ActorUserId = http.User.GetUserId(),
        Action = action,
        EntityType = nameof(Product),
        EntityId = product.Id,
        DetailsJson = JsonSerializer.Serialize(new
        {
            name = product.Name,
            brand = product.Brand,
            volumeMl = product.VolumeMl,
        }),
        CreatedAt = now,
    };

    private static AdminProductDto ToDto(Product product) => new(
        product.Id, product.Name, product.Brand, product.VolumeMl, product.Version, product.ArchivedAt);

    private static IResult NotFound(HttpContext http) =>
        Error(http, StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Product not found.");

    private static IResult Exists(HttpContext http) =>
        Error(http, StatusCodes.Status409Conflict, ErrorCodes.ProductExists,
            "A product with this name and volume already exists.");

    private static IResult VersionRequired(HttpContext http) =>
        Error(http, StatusCodes.Status422UnprocessableEntity, ErrorCodes.ValidationFailed, "version is required.");

    private static IResult VersionConflict(HttpContext http) =>
        Error(http, StatusCodes.Status409Conflict, ErrorCodes.VersionConflict,
            "The product has been changed by someone else. Reload it.");

    private static IResult Error(HttpContext http, int status, string code, string message) =>
        ErrorResponses.Result(http, status, code, message);
}

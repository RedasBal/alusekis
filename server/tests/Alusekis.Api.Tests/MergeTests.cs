using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alusekis.Api.Admin;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Domain;
using Alusekis.Api.Seeding;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Tests;

public sealed class MergeTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string Products = "/api/v1/admin/products";
    private const string Stores = "/api/v1/admin/stores";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TestDatabase _database = new();
    private readonly FakeClock _clock = new();
    private readonly AuthApiFactory _factory;
    private readonly HttpClient _client;
    private int _users;

    public MergeTests()
    {
        _factory = new AuthApiFactory(_database.ConnectionString, _clock, new CapturingEmailSender());
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _database.Dispose();
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Two products of 500 ml and one of 330 ml, two stores. The source product has two prices
    /// (one reported) in store A, the target has one in store B.
    /// </summary>
    private sealed record Seed(
        long Source, long Target, long Other, long StoreA, long StoreB, long ReportId, long ReportedPrice);

    // ---------- success ----------

    [Fact]
    public async Task Merging_products_moves_every_price_archives_the_source_and_is_audited()
    {
        var seed = await SeedAsync();
        var (token, adminId) = await SignInAsync(Role.Admin);
        var before = await SnapshotAsync();

        var response = await MergeAsync(token, Products, seed.Source, seed.Target);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<MergeResultDto>(Json))!;
        Assert.Equal(2, result.MovedPrices);

        await using var db = _database.CreateContext();
        var prices = await db.PriceEntries.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        Assert.Equal(3, prices.Count);
        Assert.All(prices, p => Assert.Equal(seed.Target, p.ProductId));
        // Nothing about a price changes but its product.
        Assert.Equal(
            before.Prices,
            prices.Select(p => (p.Id, p.StoreId, p.PriceCents, p.Status, p.ObservedAt)));

        var report = await db.Reports.AsNoTracking().Include(r => r.PriceEntry).SingleAsync();
        Assert.Equal(seed.ReportedPrice, report.PriceEntryId);
        Assert.Equal(seed.Target, report.PriceEntry.ProductId);

        Assert.NotNull((await db.Products.AsNoTracking().SingleAsync(p => p.Id == seed.Source)).ArchivedAt);
        Assert.Null((await db.Products.AsNoTracking().SingleAsync(p => p.Id == seed.Target)).ArchivedAt);

        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.Action == AuditActions.ProductMerged);
        Assert.Equal((nameof(Product), seed.Source, adminId), (audit.EntityType, audit.EntityId!.Value, audit.ActorUserId!.Value));
        Assert.Equal(Now, audit.CreatedAt);

        // The target now shows the whole history.
        var history = await _client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/products/{seed.Target}/stores/{seed.StoreA}/history");
        Assert.Equal(2, history.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Merging_stores_moves_their_prices_too()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await MergeAsync(token, Stores, seed.StoreA, seed.StoreB);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = _database.CreateContext();
        Assert.All(await db.PriceEntries.AsNoTracking().ToListAsync(), p => Assert.Equal(seed.StoreB, p.StoreId));
        Assert.NotNull((await db.Stores.AsNoTracking().SingleAsync(s => s.Id == seed.StoreA)).ArchivedAt);
        Assert.Equal(1, await db.AuditEntries.CountAsync(a => a.Action == AuditActions.StoreMerged));
    }

    [Fact]
    public async Task The_preview_names_both_objects_and_counts_the_prices_without_changing_anything()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        var before = await SnapshotAsync();

        var response = await SendAsync(
            token, HttpMethod.Get, $"{Products}/merge-preview?sourceId={seed.Source}&targetId={seed.Target}");

        var preview = (await response.Content.ReadFromJsonAsync<MergePreviewDto>(Json))!;
        Assert.Equal("Alus dublis, 500 ml", preview.Source.Title);
        Assert.Equal("Alus, 500 ml", preview.Target.Title);
        Assert.Equal(2, preview.PriceCount);
        await AssertUnchangedAsync(before);
    }

    [Fact]
    public async Task An_already_archived_source_can_still_be_merged()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        await SendAsync(token, HttpMethod.Post, $"{Products}/{seed.Source}/archive", new { version = 0 });

        var response = await MergeAsync(token, Products, seed.Source, seed.Target, sourceVersion: 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---------- refused ----------

    [Fact]
    public async Task Different_volumes_are_not_merged()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        var before = await SnapshotAsync();

        var response = await MergeAsync(token, Products, seed.Source, seed.Other);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.MergeVolumeMismatch, await CodeAsync(response));
        await AssertUnchangedAsync(before);
    }

    [Theory]
    [InlineData(Products)]
    [InlineData(Stores)]
    public async Task The_same_object_twice_is_422(string path)
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        var id = path == Products ? seed.Source : seed.StoreA;
        var before = await SnapshotAsync();

        var response = await MergeAsync(token, path, id, id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.MergeSameObject, await CodeAsync(response));
        await AssertUnchangedAsync(before);
    }

    [Theory]
    [InlineData(Products, true)]
    [InlineData(Products, false)]
    [InlineData(Stores, true)]
    [InlineData(Stores, false)]
    public async Task An_unknown_source_or_target_is_404(string path, bool unknownSource)
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        var known = path == Products ? seed.Source : seed.StoreA;
        var before = await SnapshotAsync();

        var response = await MergeAsync(
            token, path, unknownSource ? 999_999 : known, unknownSource ? known : 999_999);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertUnchangedAsync(before);
    }

    [Fact]
    public async Task An_archived_target_a_second_merge_and_a_stale_version_are_409()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);

        var stale = await MergeAsync(token, Products, seed.Source, seed.Target, targetVersion: 7);
        Assert.Equal(ErrorCodes.VersionConflict, await CodeAsync(stale));

        await MergeAsync(token, Products, seed.Source, seed.Target);
        var again = await MergeAsync(token, Products, seed.Source, seed.Target, sourceVersion: 1);
        var intoArchived = await MergeAsync(token, Products, seed.Target, seed.Source, sourceVersion: 0, targetVersion: 1);

        Assert.Equal(ErrorCodes.AlreadyMerged, await CodeAsync(again));
        Assert.Equal(ErrorCodes.ProductArchived, await CodeAsync(intoArchived));
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.CatalogMerges.CountAsync());
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(Role.User, HttpStatusCode.Forbidden)]
    public async Task Only_an_administrator_may_merge(Role? role, HttpStatusCode expected)
    {
        var seed = await SeedAsync();
        var token = role is { } r ? (await SignInAsync(r)).Token : null;
        var before = await SnapshotAsync();

        var merge = await MergeAsync(token, Products, seed.Source, seed.Target);
        var stores = await MergeAsync(token, Stores, seed.StoreA, seed.StoreB);
        var preview = await SendAsync(
            token, HttpMethod.Get, $"{Products}/merge-preview?sourceId={seed.Source}&targetId={seed.Target}");

        Assert.All([merge, stores, preview], response => Assert.Equal(expected, response.StatusCode));
        await AssertUnchangedAsync(before);
    }

    // ---------- one transaction ----------

    [Theory]
    [InlineData("BEFORE INSERT ON \"AuditEntries\"")] // after the prices have moved
    [InlineData("BEFORE UPDATE ON \"Products\"")] // while archiving the source
    public async Task A_failure_in_the_middle_changes_nothing(string failingStep)
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        var before = await SnapshotAsync();
        await using (var db = _database.CreateContext())
        {
#pragma warning disable EF1002 // the test chooses the step, there is no user input
            await db.Database.ExecuteSqlRawAsync(
                $"CREATE TRIGGER \"TR_Test_Fail\" {failingStep} BEGIN SELECT RAISE(ABORT, 'simulated failure'); END;");
#pragma warning restore EF1002
        }

        var response = await MergeAsync(token, Products, seed.Source, seed.Target);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await AssertUnchangedAsync(before);
    }

    // ---------- the database guard ----------

    [Fact]
    public async Task A_price_still_cannot_move_without_a_recorded_merge()
    {
        var seed = await SeedAsync();
        await using var db = _database.CreateContext();

        await Assert.ThrowsAsync<SqliteException>(() => db.PriceEntries
            .Where(p => p.ProductId == seed.Source)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ProductId, seed.Target)));
        await Assert.ThrowsAsync<SqliteException>(() => db.PriceEntries
            .Where(p => p.StoreId == seed.StoreA)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.StoreId, seed.StoreB)));
        await Assert.ThrowsAsync<SqliteException>(() => db.PriceEntries
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.PriceCents, 1)));
    }

    // ---------- seed ----------

    [Fact]
    public async Task Seeding_again_does_not_bring_back_the_prices_of_a_merged_product()
    {
        await using (var db = _database.CreateContext())
        {
            await new DataSeeder(db).SeedAsync();
        }

        long source, target;
        await using (var db = _database.CreateContext())
        {
            var same = await db.Products.AsNoTracking().Where(p => p.VolumeMl == 500).OrderBy(p => p.Id).Take(2).ToListAsync();
            (source, target) = (same[0].Id, same[1].Id);
        }

        var (token, _) = await SignInAsync(Role.Admin);
        Assert.Equal(HttpStatusCode.OK, (await MergeAsync(token, Products, source, target)).StatusCode);

        await using var again = _database.CreateContext();
        await new DataSeeder(again).SeedAsync();

        Assert.False(await again.PriceEntries.AnyAsync(p => p.ProductId == source));
    }

    // ---------- helpers ----------

    private Task<HttpResponseMessage> SendAsync(string? token, HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    private Task<HttpResponseMessage> MergeAsync(
        string? token, string path, long sourceId, long targetId, long sourceVersion = 0, long targetVersion = 0) =>
        SendAsync(token, HttpMethod.Post, path + "/merge", new { sourceId, targetId, sourceVersion, targetVersion });

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!.Code;

    private sealed record Snapshot(
        List<(long Id, long StoreId, int Cents, PriceStatus Status, DateTime ObservedAt)> Prices,
        List<(long Id, long ProductId, long StoreId)> Owners,
        int ArchivedProducts,
        int ArchivedStores);

    private async Task<Snapshot> SnapshotAsync()
    {
        await using var db = _database.CreateContext();
        var prices = await db.PriceEntries.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        return new Snapshot(
            prices.Select(p => (p.Id, p.StoreId, p.PriceCents, p.Status, p.ObservedAt)).ToList(),
            prices.Select(p => (p.Id, p.ProductId, p.StoreId)).ToList(),
            await db.Products.CountAsync(p => p.ArchivedAt != null),
            await db.Stores.CountAsync(s => s.ArchivedAt != null));
    }

    private async Task AssertUnchangedAsync(Snapshot before)
    {
        var after = await SnapshotAsync();
        Assert.Equal(before.Owners, after.Owners);
        Assert.Equal(before.Prices, after.Prices);
        Assert.Equal((before.ArchivedProducts, before.ArchivedStores), (after.ArchivedProducts, after.ArchivedStores));
        await using var db = _database.CreateContext();
        Assert.Equal(0, await db.CatalogMerges.CountAsync());
        Assert.Equal(0, await db.AuditEntries.CountAsync(a => a.Action.EndsWith(".merged")));
    }

    private async Task<Seed> SeedAsync()
    {
        await using var db = _database.CreateContext();
        var city = new City { Name = "Vilnius", NormalizedName = "vilnius" };
        db.Cities.Add(city);
        await db.SaveChangesAsync();

        Store NewStore(string name) => new() { CityId = city.Id, Name = name, Address = "A g. 1", CreatedAt = Now };
        Product NewProduct(string name, int volume) =>
            new() { Name = name, NormalizedName = name.ToLowerInvariant(), VolumeMl = volume, CreatedAt = Now };

        var storeA = NewStore("Iki");
        var storeB = NewStore("Maxima");
        var source = NewProduct("Alus dublis", 500);
        var target = NewProduct("Alus", 500);
        var other = NewProduct("Alus", 330);
        db.AddRange(storeA, storeB, source, target, other);
        await db.SaveChangesAsync();

        PriceEntry Price(long product, long store, int cents, int daysAgo) => new()
        {
            ProductId = product,
            StoreId = store,
            PriceCents = cents,
            Status = PriceStatus.Approved,
            ObservedAt = Now.AddDays(-daysAgo),
            CreatedAt = Now.AddDays(-daysAgo),
        };

        var older = Price(source.Id, storeA.Id, 120, 5);
        var newer = Price(source.Id, storeA.Id, 130, 2);
        var targets = Price(target.Id, storeB.Id, 140, 1);
        db.PriceEntries.AddRange(older, newer, targets);
        await db.SaveChangesAsync();

        var report = new Report
        {
            PriceEntryId = newer.Id,
            Reason = ReportReason.WrongPrice,
            Status = ReportStatus.New,
            SubmittedAt = Now,
        };
        db.Reports.Add(report);
        await db.SaveChangesAsync();

        return new Seed(source.Id, target.Id, other.Id, storeA.Id, storeB.Id, report.Id, newer.Id);
    }

    private async Task<(string Token, long UserId)> SignInAsync(Role role)
    {
        var email = $"user{++_users}@example.lt";
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;

        await using var db = _database.CreateContext();
        (await db.Users.SingleAsync(u => u.Id == auth.User.Id)).Role = role;
        await db.SaveChangesAsync();
        return (auth.Token, auth.User.Id);
    }
}

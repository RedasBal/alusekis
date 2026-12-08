using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Domain;
using Alusekis.Api.Seeding;
using Alusekis.Api.Stores;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Tests;

public sealed class AdminStoreTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string Path = "/api/v1/admin/stores";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TestDatabase _database = new();
    private readonly FakeClock _clock = new();
    private readonly AuthApiFactory _factory;
    private readonly HttpClient _client;
    private readonly long _cityId;
    private int _users;

    public AdminStoreTests()
    {
        _factory = new AuthApiFactory(_database.ConnectionString, _clock, new CapturingEmailSender());
        _client = _factory.CreateClient();

        using var db = _database.CreateContext();
        var city = new City { Name = "Vilnius", NormalizedName = "vilnius" };
        db.Cities.Add(city);
        db.SaveChanges();
        _cityId = city.Id;
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _database.Dispose();
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    // ---------- create ----------

    [Fact]
    public async Task Creating_stores_the_store_and_the_audit_entry()
    {
        var (token, adminId) = await SignInAsync(Role.Admin);

        var response = await SendAsync(token, HttpMethod.Post, Path, Body("  Šilas  ", " Ozo g. 1 "));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var store = await ReadStoreAsync(response);
        Assert.Equal("Šilas", store.Name);
        Assert.Equal("Ozo g. 1", store.Address);
        Assert.Equal("Vilnius", store.City.Name);
        Assert.Equal(54.7, store.Latitude);
        Assert.Equal(25.2, store.Longitude);
        Assert.Equal(0, store.Version);
        Assert.Null(store.ArchivedAt);
        await AssertAuditAsync(AuditActions.StoreCreated, store.Id, adminId);
    }

    [Theory]
    [InlineData(-90, -180)]
    [InlineData(90, 180)]
    public async Task The_coordinate_limits_themselves_are_accepted(double latitude, double longitude)
    {
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await SendAsync(token, HttpMethod.Post, Path, Body(latitude: latitude, longitude: longitude));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData(90.0001, 25.0, ErrorCodes.LatitudeInvalid)]
    [InlineData(-90.0001, 25.0, ErrorCodes.LatitudeInvalid)]
    [InlineData(null, 25.0, ErrorCodes.LatitudeInvalid)]
    [InlineData(54.0, 180.0001, ErrorCodes.LongitudeInvalid)]
    [InlineData(54.0, -180.0001, ErrorCodes.LongitudeInvalid)]
    [InlineData(54.0, null, ErrorCodes.LongitudeInvalid)]
    public async Task Wrong_coordinates_are_422_and_nothing_is_written(double? latitude, double? longitude, string code)
    {
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await SendAsync(token, HttpMethod.Post, Path, Body(latitude: latitude, longitude: longitude));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, (await ReadErrorAsync(response)).Code);
        await AssertNothingWrittenAsync();
    }

    [Theory]
    [InlineData("", "Ozo g. 1", ErrorCodes.NameInvalid)]
    [InlineData("   ", "Ozo g. 1", ErrorCodes.NameInvalid)]
    [InlineData("Šilas", "", ErrorCodes.AddressInvalid)]
    public async Task A_missing_name_or_address_is_422(string name, string address, string code)
    {
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await SendAsync(token, HttpMethod.Post, Path, Body(name, address));

        Assert.Equal(code, (await ReadErrorAsync(response)).Code);
        await AssertNothingWrittenAsync();
    }

    [Fact]
    public async Task An_unknown_city_is_422()
    {
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await SendAsync(token, HttpMethod.Post, Path, Body(cityId: 999));

        Assert.Equal(ErrorCodes.CityInvalid, (await ReadErrorAsync(response)).Code);
        await AssertNothingWrittenAsync();
    }

    [Fact]
    public async Task The_same_store_again_is_409_ignoring_case_and_diacritics()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        await CreateAsync(token, "Šilas", "Žirmūnų g. 1");

        var response = await SendAsync(token, HttpMethod.Post, Path, Body("SILAS", "zirmunu g. 1"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.StoreExists, (await ReadErrorAsync(response)).Code);
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.Stores.CountAsync());
    }

    // ---------- edit ----------

    [Fact]
    public async Task Editing_changes_the_store_raises_the_version_and_is_audited()
    {
        var (token, adminId) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(token);

        var response = await SendAsync(
            token, HttpMethod.Put, $"{Path}/{store.Id}", Body("Naujas", "Kita g. 2", 55, 24, version: 0));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadStoreAsync(response);
        Assert.Equal("Naujas", updated.Name);
        Assert.Equal(55, updated.Latitude);
        Assert.Equal(1, updated.Version);
        await AssertAuditAsync(AuditActions.StoreUpdated, store.Id, adminId);
    }

    [Fact]
    public async Task A_stale_version_is_409_and_changes_nothing()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(token);
        await SendAsync(token, HttpMethod.Put, $"{Path}/{store.Id}", Body("Pirmas", version: 0));

        var edit = await SendAsync(token, HttpMethod.Put, $"{Path}/{store.Id}", Body("Antras", version: 0));
        var archive = await SendAsync(token, HttpMethod.Post, $"{Path}/{store.Id}/archive", new { version = 0 });

        Assert.Equal(ErrorCodes.VersionConflict, (await ReadErrorAsync(edit)).Code);
        Assert.Equal(HttpStatusCode.Conflict, archive.StatusCode);
        await using var db = _database.CreateContext();
        var stored = await db.Stores.AsNoTracking().SingleAsync();
        Assert.Equal("Pirmas", stored.Name);
        Assert.Null(stored.ArchivedAt);
        Assert.Equal(2, await db.AuditEntries.CountAsync(a => a.EntityType == nameof(Store)));
    }

    [Fact]
    public async Task Editing_into_another_stores_name_and_address_is_409()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        await CreateAsync(token, "Pirmas", "A g. 1");
        var second = await CreateAsync(token, "Antras", "B g. 2");

        var response = await SendAsync(
            token, HttpMethod.Put, $"{Path}/{second.Id}", Body("pirmas", "a g. 1", version: 0));

        Assert.Equal(ErrorCodes.StoreExists, (await ReadErrorAsync(response)).Code);
    }

    [Fact]
    public async Task Editing_without_a_version_or_an_unknown_store_is_refused()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(token);

        var noVersion = await SendAsync(token, HttpMethod.Put, $"{Path}/{store.Id}", Body());
        var unknown = await SendAsync(token, HttpMethod.Put, $"{Path}/999999", Body(version: 0));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, noVersion.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // ---------- archive ----------

    [Fact]
    public async Task Archiving_is_audited_and_an_archived_store_cannot_be_changed()
    {
        var (token, adminId) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(token);

        var response = await SendAsync(token, HttpMethod.Post, $"{Path}/{store.Id}/archive", new { version = 0 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var archived = await ReadStoreAsync(response);
        Assert.Equal(Now, archived.ArchivedAt);
        await AssertAuditAsync(AuditActions.StoreArchived, store.Id, adminId);

        var edit = await SendAsync(token, HttpMethod.Put, $"{Path}/{store.Id}", Body("Naujas", version: 1));
        Assert.Equal(ErrorCodes.StoreArchived, (await ReadErrorAsync(edit)).Code);
    }

    [Fact]
    public async Task An_archived_store_leaves_the_public_lists_but_keeps_its_history()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(token, latitude: 54.7, longitude: 25.2);
        var productId = await ProductWithPriceAsync(store.Id);

        await SendAsync(token, HttpMethod.Post, $"{Path}/{store.Id}/archive", new { version = 0 });

        Assert.Empty((await GetJsonAsync($"/api/v1/stores?cityId={_cityId}")).GetProperty("items").EnumerateArray());
        Assert.Empty((await GetJsonAsync("/api/v1/stores?lat=54.7&lng=25.2&radiusKm=5"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/stores/{store.Id}/prices")).StatusCode);
        Assert.Empty((await GetJsonAsync($"/api/v1/products/{productId}/prices")).GetProperty("items").EnumerateArray());
        var found = (await GetJsonAsync("/api/v1/products/search?q=alus")).GetProperty("items")[0];
        Assert.False(found.TryGetProperty("lowestPrice", out _));

        var history = await GetJsonAsync($"/api/v1/products/{productId}/stores/{store.Id}/history");
        Assert.Single(history.GetProperty("items").EnumerateArray());
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.PriceEntries.CountAsync());
    }

    [Fact]
    public async Task No_new_price_is_accepted_for_an_archived_store()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(token);
        var productId = await ProductWithPriceAsync(store.Id);
        await SendAsync(token, HttpMethod.Post, $"{Path}/{store.Id}/archive", new { version = 0 });
        var (user, _) = await SignInAsync(Role.User);

        var price = await SendAsync(user, HttpMethod.Post, "/api/v1/prices",
            new { productId, storeId = store.Id, priceCents = 150, idempotencyKey = "p" });
        var product = await SendAsync(user, HttpMethod.Post, "/api/v1/products",
            new { name = "Naujas alus", volumeMl = 500, storeId = store.Id, priceCents = 150, idempotencyKey = "n" });

        Assert.Equal(ErrorCodes.StoreArchived, (await ReadErrorAsync(price)).Code);
        Assert.Equal(ErrorCodes.StoreArchived, (await ReadErrorAsync(product)).Code);
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.PriceEntries.CountAsync());
        Assert.Equal(1, await db.Products.CountAsync());
    }

    // ---------- list ----------

    [Fact]
    public async Task The_list_can_be_searched_and_shows_archived_stores_only_when_asked()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        await CreateAsync(token, "Šilas", "Ozo g. 1");
        var old = await CreateAsync(token, "Norfa", "Šeškinės g. 12");
        await SendAsync(token, HttpMethod.Post, $"{Path}/{old.Id}/archive", new { version = 0 });

        Assert.Equal(["Šilas"], await NamesAsync(token, ""));
        Assert.Equal(["Norfa", "Šilas"], await NamesAsync(token, "?includeArchived=true"));
        Assert.Equal(["Norfa"], await NamesAsync(token, "?includeArchived=true&q=seskines"));
        Assert.Empty(await NamesAsync(token, "?q=nera"));
    }

    // ---------- who may ----------

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(Role.User, HttpStatusCode.Forbidden)]
    public async Task Only_an_administrator_may_manage_stores(Role? role, HttpStatusCode expected)
    {
        var (admin, _) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(admin);
        var token = role is { } r ? (await SignInAsync(r)).Token : null;

        HttpResponseMessage[] responses =
        [
            await SendAsync(token, HttpMethod.Get, Path),
            await SendAsync(token, HttpMethod.Get, $"{Path}/{store.Id}"),
            await SendAsync(token, HttpMethod.Post, Path, Body("Kitas")),
            await SendAsync(token, HttpMethod.Put, $"{Path}/{store.Id}", Body("Kitas", version: 0)),
            await SendAsync(token, HttpMethod.Post, $"{Path}/{store.Id}/archive", new { version = 0 }),
        ];

        Assert.All(responses, response => Assert.Equal(expected, response.StatusCode));
        await using var db = _database.CreateContext();
        var stored = await db.Stores.AsNoTracking().SingleAsync();
        Assert.Equal((store.Name, 0L), (stored.Name, stored.Version));
    }

    // ---------- one transaction ----------

    [Fact]
    public async Task When_the_audit_entry_cannot_be_written_nothing_changes()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var store = await CreateAsync(token);
        await using (var db = _database.CreateContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER \"TR_Test_Fail\" BEFORE INSERT ON \"AuditEntries\" " +
                "BEGIN SELECT RAISE(ABORT, 'simulated failure'); END;");
        }

        var create = await SendAsync(token, HttpMethod.Post, Path, Body("Kitas"));
        var archive = await SendAsync(token, HttpMethod.Post, $"{Path}/{store.Id}/archive", new { version = 0 });

        Assert.Equal(HttpStatusCode.InternalServerError, create.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, archive.StatusCode);
        await using var after = _database.CreateContext();
        Assert.Null((await after.Stores.AsNoTracking().SingleAsync()).ArchivedAt);
    }

    // ---------- seed ----------

    [Fact]
    public async Task Seeding_again_keeps_coordinates_an_administrator_changed()
    {
        await using (var db = _database.CreateContext())
        {
            await new DataSeeder(db).SeedAsync();
            var store = await db.Stores.OrderBy(s => s.Id).FirstAsync();
            store.Latitude = 1;
            await db.SaveChangesAsync();
        }

        await using var again = _database.CreateContext();
        await new DataSeeder(again).SeedAsync();

        Assert.Equal(1, (await again.Stores.AsNoTracking().OrderBy(s => s.Id).FirstAsync()).Latitude);
    }

    // ---------- helpers ----------

    private object Body(
        string name = "Šilas",
        string address = "Ozo g. 1",
        double? latitude = 54.7,
        double? longitude = 25.2,
        long? cityId = null,
        long? version = null) =>
        new { name, address, cityId = cityId ?? _cityId, latitude, longitude, version };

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

    private async Task<AdminStoreDto> CreateAsync(
        string token,
        string name = "Šilas",
        string address = "Ozo g. 1",
        double latitude = 54.7,
        double longitude = 25.2)
    {
        var response = await SendAsync(token, HttpMethod.Post, Path, Body(name, address, latitude, longitude));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadStoreAsync(response);
    }

    private async Task<string[]> NamesAsync(string token, string query)
    {
        var response = await SendAsync(token, HttpMethod.Get, Path + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await response.Content.ReadFromJsonAsync<AdminStoresResponse>(Json))!;
        return list.Items.Select(s => s.Name).ToArray();
    }

    private async Task<JsonElement> GetJsonAsync(string path) =>
        await _client.GetFromJsonAsync<JsonElement>(path);

    private static async Task<AdminStoreDto> ReadStoreAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<AdminStoreDto>(Json))!;

    private static async Task<ErrorDto> ReadErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!;

    private async Task AssertAuditAsync(string action, long storeId, long adminId)
    {
        await using var db = _database.CreateContext();
        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.Action == action);
        Assert.Equal(nameof(Store), audit.EntityType);
        Assert.Equal(storeId, audit.EntityId);
        Assert.Equal(adminId, audit.ActorUserId);
        Assert.Equal(Now, audit.CreatedAt);
    }

    private async Task AssertNothingWrittenAsync()
    {
        await using var db = _database.CreateContext();
        Assert.Equal(0, await db.Stores.CountAsync());
        Assert.Equal(0, await db.AuditEntries.CountAsync(a => a.EntityType == nameof(Store)));
    }

    private async Task<long> ProductWithPriceAsync(long storeId)
    {
        await using var db = _database.CreateContext();
        var product = new Product { Name = "Alus", NormalizedName = "alus", VolumeMl = 500, CreatedAt = Now };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        db.PriceEntries.Add(new PriceEntry
        {
            ProductId = product.Id,
            StoreId = storeId,
            PriceCents = 149,
            Status = PriceStatus.Approved,
            ObservedAt = Now.AddDays(-1),
            CreatedAt = Now.AddDays(-1),
        });
        await db.SaveChangesAsync();
        return product.Id;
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

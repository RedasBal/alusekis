using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Domain;
using Alusekis.Api.Products;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Tests;

public sealed class AdminProductTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string Path = "/api/v1/admin/products";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TestDatabase _database = new();
    private readonly FakeClock _clock = new();
    private readonly AuthApiFactory _factory;
    private readonly HttpClient _client;
    private int _users;

    public AdminProductTests()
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

    // ---------- create ----------

    [Fact]
    public async Task Creating_stores_the_product_and_the_audit_entry()
    {
        var (token, adminId) = await SignInAsync(Role.Admin);

        var response = await SendAsync(
            token, HttpMethod.Post, Path, new { name = "  Švyturys Ekstra ", brand = " Švyturys ", volumeMl = 500 });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var product = await ReadProductAsync(response);
        Assert.Equal(("Švyturys Ekstra", "Švyturys", 500), (product.Name, product.Brand, product.VolumeMl));
        Assert.Equal(0, product.Version);
        Assert.Null(product.ArchivedAt);
        await AssertAuditAsync(AuditActions.ProductCreated, product.Id, adminId);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(150, 50_000)]
    public async Task The_name_and_volume_limits_themselves_are_accepted(int nameLength, int volumeMl)
    {
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await SendAsync(
            token, HttpMethod.Post, Path, new { name = new string('a', nameLength), volumeMl });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData(1, 500, ErrorCodes.NameInvalid)]
    [InlineData(151, 500, ErrorCodes.NameInvalid)]
    [InlineData(5, 0, ErrorCodes.VolumeInvalid)]
    [InlineData(5, 50_001, ErrorCodes.VolumeInvalid)]
    [InlineData(5, null, ErrorCodes.VolumeInvalid)]
    public async Task A_wrong_name_or_volume_is_422_and_nothing_is_written(int nameLength, int? volumeMl, string code)
    {
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await SendAsync(
            token, HttpMethod.Post, Path, new { name = new string('a', nameLength), volumeMl });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, (await ReadErrorAsync(response)).Code);
        await using var db = _database.CreateContext();
        Assert.Equal(0, await db.Products.CountAsync());
    }

    [Fact]
    public async Task The_same_normalized_name_and_volume_is_409_but_another_volume_is_fine()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        await CreateAsync(token, "Švyturys Ekstra", 500);

        var duplicate = await SendAsync(
            token, HttpMethod.Post, Path, new { name = "  SVYTURYS   ekstra", volumeMl = 500 });
        var other = await SendAsync(token, HttpMethod.Post, Path, new { name = "Švyturys Ekstra", volumeMl = 330 });

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(ErrorCodes.ProductExists, (await ReadErrorAsync(duplicate)).Code);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }

    // ---------- edit ----------

    [Fact]
    public async Task Editing_changes_the_product_and_search_finds_the_new_name()
    {
        var (token, adminId) = await SignInAsync(Role.Admin);
        var product = await CreateAsync(token, "Senas", 500);

        var response = await SendAsync(
            token, HttpMethod.Put, $"{Path}/{product.Id}", new { name = "Žalgiris", volumeMl = 330, version = 0 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadProductAsync(response);
        Assert.Equal(("Žalgiris", 330, 1L), (updated.Name, updated.VolumeMl, updated.Version));
        Assert.Equal(["Žalgiris"], await SearchAsync("zalgiris"));
        await AssertAuditAsync(AuditActions.ProductUpdated, product.Id, adminId);
    }

    [Fact]
    public async Task A_stale_version_is_409_and_changes_nothing()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var product = await CreateAsync(token, "Senas", 500);
        await SendAsync(token, HttpMethod.Put, $"{Path}/{product.Id}", new { name = "Pirmas", volumeMl = 500, version = 0 });

        var edit = await SendAsync(
            token, HttpMethod.Put, $"{Path}/{product.Id}", new { name = "Antras", volumeMl = 500, version = 0 });
        var archive = await SendAsync(token, HttpMethod.Post, $"{Path}/{product.Id}/archive", new { version = 0 });

        Assert.Equal(ErrorCodes.VersionConflict, (await ReadErrorAsync(edit)).Code);
        Assert.Equal(ErrorCodes.VersionConflict, (await ReadErrorAsync(archive)).Code);
        await using var db = _database.CreateContext();
        var stored = await db.Products.AsNoTracking().SingleAsync();
        Assert.Equal("Pirmas", stored.Name);
        Assert.Null(stored.ArchivedAt);
    }

    [Fact]
    public async Task Editing_into_another_products_name_and_volume_is_409()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        await CreateAsync(token, "Pirmas", 500);
        var second = await CreateAsync(token, "Antras", 500);

        var response = await SendAsync(
            token, HttpMethod.Put, $"{Path}/{second.Id}", new { name = "pirmas", volumeMl = 500, version = 0 });

        Assert.Equal(ErrorCodes.ProductExists, (await ReadErrorAsync(response)).Code);
    }

    // ---------- archive ----------

    [Fact]
    public async Task Archiving_is_audited_and_an_archived_product_cannot_be_changed()
    {
        var (token, adminId) = await SignInAsync(Role.Admin);
        var product = await CreateAsync(token, "Alus", 500);

        var response = await SendAsync(token, HttpMethod.Post, $"{Path}/{product.Id}/archive", new { version = 0 });

        Assert.Equal(Now, (await ReadProductAsync(response)).ArchivedAt);
        await AssertAuditAsync(AuditActions.ProductArchived, product.Id, adminId);
        var edit = await SendAsync(
            token, HttpMethod.Put, $"{Path}/{product.Id}", new { name = "Kitas", volumeMl = 500, version = 1 });
        Assert.Equal(ErrorCodes.ProductArchived, (await ReadErrorAsync(edit)).Code);
    }

    [Fact]
    public async Task An_archived_product_leaves_search_and_lists_but_keeps_its_history()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var product = await CreateAsync(token, "Alus", 500);
        var storeId = await StoreWithPriceAsync(product.Id);

        await SendAsync(token, HttpMethod.Post, $"{Path}/{product.Id}/archive", new { version = 0 });

        Assert.Empty(await SearchAsync("alus"));
        var store = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/stores/{storeId}/prices");
        Assert.Equal(0, store.GetProperty("total").GetInt32());
        Assert.Equal(
            HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/products/{product.Id}/prices")).StatusCode);

        var history = await _client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/products/{product.Id}/stores/{storeId}/history");
        Assert.Single(history.GetProperty("items").EnumerateArray());
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.PriceEntries.CountAsync());
    }

    [Fact]
    public async Task No_new_price_is_accepted_for_an_archived_product_and_it_is_not_suggested()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var product = await CreateAsync(token, "Alus", 500);
        var storeId = await StoreWithPriceAsync(product.Id);
        await SendAsync(token, HttpMethod.Post, $"{Path}/{product.Id}/archive", new { version = 0 });
        var (user, _) = await SignInAsync(Role.User);

        var price = await SendAsync(user, HttpMethod.Post, "/api/v1/prices",
            new { productId = product.Id, storeId, priceCents = 150, idempotencyKey = "p" });
        var again = await SendAsync(user, HttpMethod.Post, "/api/v1/products",
            new { name = "alus", volumeMl = 500, storeId, priceCents = 150, idempotencyKey = "n" });

        Assert.Equal(ErrorCodes.ProductArchived, (await ReadErrorAsync(price)).Code);
        var text = await again.Content.ReadAsStringAsync();
        Assert.Contains(ErrorCodes.ProductArchived, text);
        Assert.DoesNotContain("existingProduct", text);
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.PriceEntries.CountAsync());
        Assert.Equal(1, await db.Products.CountAsync());
    }

    // ---------- list ----------

    [Fact]
    public async Task The_list_can_be_searched_and_shows_archived_products_only_when_asked()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        await CreateAsync(token, "Utenos", 500);
        var old = await CreateAsync(token, "Švyturys", 500);
        await SendAsync(token, HttpMethod.Post, $"{Path}/{old.Id}/archive", new { version = 0 });

        Assert.Equal(["Utenos"], await NamesAsync(token, ""));
        Assert.Equal(["Švyturys", "Utenos"], await NamesAsync(token, "?includeArchived=true"));
        Assert.Equal(["Švyturys"], await NamesAsync(token, "?includeArchived=true&q=svyt"));
        Assert.Empty(await NamesAsync(token, "?q=svyt"));
    }

    // ---------- who may ----------

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(Role.User, HttpStatusCode.Forbidden)]
    public async Task Only_an_administrator_may_manage_products(Role? role, HttpStatusCode expected)
    {
        var (admin, _) = await SignInAsync(Role.Admin);
        var product = await CreateAsync(admin, "Alus", 500);
        var token = role is { } r ? (await SignInAsync(r)).Token : null;

        HttpResponseMessage[] responses =
        [
            await SendAsync(token, HttpMethod.Get, Path),
            await SendAsync(token, HttpMethod.Get, $"{Path}/{product.Id}"),
            await SendAsync(token, HttpMethod.Post, Path, new { name = "Kitas", volumeMl = 500 }),
            await SendAsync(token, HttpMethod.Put, $"{Path}/{product.Id}", new { name = "Kitas", volumeMl = 500, version = 0 }),
            await SendAsync(token, HttpMethod.Post, $"{Path}/{product.Id}/archive", new { version = 0 }),
        ];

        Assert.All(responses, response => Assert.Equal(expected, response.StatusCode));
        await using var db = _database.CreateContext();
        var stored = await db.Products.AsNoTracking().SingleAsync();
        Assert.Equal(("Alus", 0L), (stored.Name, stored.Version));
        Assert.Null(stored.ArchivedAt);
    }

    // ---------- one transaction ----------

    [Fact]
    public async Task When_the_audit_entry_cannot_be_written_nothing_changes()
    {
        var (token, _) = await SignInAsync(Role.Admin);
        var product = await CreateAsync(token, "Alus", 500);
        await using (var db = _database.CreateContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER \"TR_Test_Fail\" BEFORE INSERT ON \"AuditEntries\" " +
                "BEGIN SELECT RAISE(ABORT, 'simulated failure'); END;");
        }

        var create = await SendAsync(token, HttpMethod.Post, Path, new { name = "Kitas", volumeMl = 500 });
        var archive = await SendAsync(token, HttpMethod.Post, $"{Path}/{product.Id}/archive", new { version = 0 });

        Assert.Equal(HttpStatusCode.InternalServerError, create.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, archive.StatusCode);
        await using var after = _database.CreateContext();
        Assert.Null((await after.Products.AsNoTracking().SingleAsync()).ArchivedAt);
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

    private async Task<AdminProductDto> CreateAsync(string token, string name, int volumeMl)
    {
        var response = await SendAsync(token, HttpMethod.Post, Path, new { name, volumeMl });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadProductAsync(response);
    }

    private async Task<string[]> NamesAsync(string token, string query)
    {
        var response = await SendAsync(token, HttpMethod.Get, Path + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await response.Content.ReadFromJsonAsync<AdminProductsResponse>(Json))!;
        return list.Items.Select(p => p.Name).ToArray();
    }

    private async Task<string[]> SearchAsync(string query)
    {
        var result = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/products/search?q={query}");
        return result.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("name").GetString()!)
            .ToArray();
    }

    private static async Task<AdminProductDto> ReadProductAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<AdminProductDto>(Json))!;

    private static async Task<ErrorDto> ReadErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!;

    private async Task AssertAuditAsync(string action, long productId, long adminId)
    {
        await using var db = _database.CreateContext();
        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.Action == action);
        Assert.Equal(nameof(Product), audit.EntityType);
        Assert.Equal(productId, audit.EntityId);
        Assert.Equal(adminId, audit.ActorUserId);
        Assert.Equal(Now, audit.CreatedAt);
    }

    private async Task<long> StoreWithPriceAsync(long productId)
    {
        await using var db = _database.CreateContext();
        var city = new City { Name = "Vilnius", NormalizedName = "vilnius" };
        db.Cities.Add(city);
        await db.SaveChangesAsync();
        var store = new Store { CityId = city.Id, Name = "Iki", Address = "A g. 1", CreatedAt = Now };
        db.Stores.Add(store);
        await db.SaveChangesAsync();
        db.PriceEntries.Add(new PriceEntry
        {
            ProductId = productId,
            StoreId = store.Id,
            PriceCents = 149,
            Status = PriceStatus.Approved,
            ObservedAt = Now.AddDays(-1),
            CreatedAt = Now.AddDays(-1),
        });
        await db.SaveChangesAsync();
        return store.Id;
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

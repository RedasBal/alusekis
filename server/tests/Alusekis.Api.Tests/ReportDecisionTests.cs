using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Domain;
using Alusekis.Api.Products;
using Alusekis.Api.Reports;
using Alusekis.Api.Stores;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Tests;

public sealed class ReportDecisionTests : IDisposable
{
    private const string Password = "correct horse battery";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TestDatabase _database = new();
    private readonly FakeClock _clock = new();
    private readonly AuthApiFactory _factory;
    private readonly HttpClient _client;
    private int _users;

    public ReportDecisionTests()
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

    private sealed record Seed(long ReportId, long PriceEntryId, long OlderPriceEntryId, long ProductId, long StoreId);

    // ---------- the two decisions ----------

    [Fact]
    public async Task Confirming_stores_the_decision_marks_the_price_wrong_and_writes_the_audit()
    {
        var seed = await SeedAsync();
        var (token, adminId) = await SignInAsync(Role.Admin);
        var before = await SnapshotAsync(seed.PriceEntryId);

        var response = await DecideAsync(token, seed.ReportId, "Confirmed", "  Patikrinta lentynoje  ", 0);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<AdminReportDto>(Json))!;
        Assert.Equal(ReportStatus.Confirmed, body.Status);
        Assert.Equal(1, body.Version);
        Assert.Equal(PriceStatus.Rejected, body.Price.Status);
        Assert.Equal("Patikrinta lentynoje", body.Decision!.Comment);

        await using var db = _database.CreateContext();
        var decision = await db.ReportDecisions.AsNoTracking().SingleAsync();
        Assert.Equal(seed.ReportId, decision.ReportId);
        Assert.Equal(ReportStatus.Confirmed, decision.Status);
        Assert.Equal(adminId, decision.AdminUserId);
        Assert.Equal(Now, decision.DecidedAt);

        var report = await db.Reports.AsNoTracking().SingleAsync();
        Assert.Equal(adminId, report.ResolvedByUserId);
        Assert.Equal(Now, report.ResolvedAt);

        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.EntityType == nameof(Report));
        Assert.Equal(AuditActions.ReportConfirmed, audit.Action);
        Assert.Equal(adminId, audit.ActorUserId);

        // Not deleted and not overwritten: only the status differs.
        Assert.Equal(2, await db.PriceEntries.CountAsync());
        Assert.Equal(before with { Status = PriceStatus.Rejected }, await SnapshotAsync(seed.PriceEntryId));
    }

    [Fact]
    public async Task Rejecting_stores_the_decision_and_leaves_the_price_alone()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        var before = await SnapshotAsync(seed.PriceEntryId);

        var response = await DecideAsync(token, seed.ReportId, "Rejected", "Kaina teisinga", 0);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = _database.CreateContext();
        Assert.Equal(ReportStatus.Rejected, (await db.Reports.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(ReportStatus.Rejected, (await db.ReportDecisions.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(
            AuditActions.ReportRejected,
            (await db.AuditEntries.AsNoTracking().SingleAsync(a => a.EntityType == nameof(Report))).Action);
        Assert.Equal(before, await SnapshotAsync(seed.PriceEntryId));
    }

    // ---------- what the public sees ----------

    [Fact]
    public async Task A_confirmed_wrong_price_disappears_from_the_latest_prices_comparison_search_and_history()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        Assert.Equal(new[] { 149 }, await ComparisonCentsAsync(seed));

        await DecideAsync(token, seed.ReportId, "Confirmed", "Klaidinga", 0);

        // The older valid price is shown again.
        Assert.Equal(new[] { 129 }, await ComparisonCentsAsync(seed));
        var store = await ReadAsync<StorePricesResponse>($"/api/v1/stores/{seed.StoreId}/prices");
        Assert.Equal(129, Assert.Single(store.Items).PriceCents);
        var search = await ReadAsync<JsonElement>("/api/v1/products/search?q=alus");
        Assert.Equal(129, search.GetProperty("items")[0].GetProperty("lowestPrice").GetProperty("priceCents").GetInt32());
        var history = await ReadAsync<JsonElement>(
            $"/api/v1/products/{seed.ProductId}/stores/{seed.StoreId}/history?days=30");
        Assert.Equal(
            [seed.OlderPriceEntryId],
            history.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("priceEntryId").GetInt64()));
    }

    [Fact]
    public async Task A_rejected_report_keeps_the_price_in_the_comparison()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);

        await DecideAsync(token, seed.ReportId, "Rejected", "Viskas gerai", 0);

        Assert.Equal(new[] { 149 }, await ComparisonCentsAsync(seed));
    }

    // ---------- input ----------

    [Theory]
    [InlineData("Confirmed", null)]
    [InlineData("Confirmed", "")]
    [InlineData("Rejected", "     ")]
    [InlineData("New", "komentaras")]
    [InlineData("1", "komentaras")]
    [InlineData(null, "komentaras")]
    public async Task A_missing_comment_or_wrong_status_is_422_and_changes_nothing(string? status, string? comment)
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await DecideAsync(token, seed.ReportId, status, comment, 0);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationFailed, (await ReadErrorAsync(response)).Code);
        await AssertUntouchedAsync(seed);
    }

    [Theory]
    [InlineData(500, HttpStatusCode.OK)]
    [InlineData(501, HttpStatusCode.UnprocessableEntity)]
    public async Task The_comment_may_have_500_characters_but_not_501(int length, HttpStatusCode expected)
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await DecideAsync(token, seed.ReportId, "Rejected", new string('ž', length), 0);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task A_missing_version_is_422()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await DecideAsync(token, seed.ReportId, "Confirmed", "komentaras", version: null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await AssertUntouchedAsync(seed);
    }

    [Fact]
    public async Task An_unknown_report_is_404()
    {
        var (token, _) = await SignInAsync(Role.Admin);

        var response = await DecideAsync(token, 999_999, "Confirmed", "komentaras", 0);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------- version and the single decision ----------

    [Fact]
    public async Task A_stale_version_is_409_and_changes_nothing()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        await using (var db = _database.CreateContext())
        {
            (await db.Reports.SingleAsync()).Version = 3;
            await db.SaveChangesAsync();
        }

        var response = await DecideAsync(token, seed.ReportId, "Confirmed", "komentaras", 2);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await ReadErrorAsync(response);
        Assert.Equal(ErrorCodes.ReportChanged, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.RequestId));
        await AssertUntouchedAsync(seed, version: 3);
    }

    [Theory]
    [InlineData(0)] // the version seen before the first decision
    [InlineData(1)] // even the current version cannot decide twice
    public async Task A_second_decision_is_409_and_the_first_one_stays(long version)
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        await DecideAsync(token, seed.ReportId, "Rejected", "pirmas", 0);

        var response = await DecideAsync(token, seed.ReportId, "Confirmed", "antras", version);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await using var db = _database.CreateContext();
        Assert.Equal("pirmas", (await db.ReportDecisions.AsNoTracking().SingleAsync()).Comment);
        Assert.Equal(ReportStatus.Rejected, (await db.Reports.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(PriceStatus.Approved, (await SnapshotAsync(seed.PriceEntryId)).Status);
    }

    [Fact]
    public async Task Two_administrators_at_once_give_exactly_one_decision()
    {
        var seed = await SeedAsync();
        var (first, _) = await SignInAsync(Role.Admin);
        var (second, _) = await SignInAsync(Role.Admin);

        var responses = await Task.WhenAll(
            DecideAsync(first, seed.ReportId, "Confirmed", "vienas", 0),
            DecideAsync(second, seed.ReportId, "Rejected", "kitas", 0));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Conflict],
            responses.Select(r => r.StatusCode).Order());
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.ReportDecisions.CountAsync());
        Assert.Equal(1, await db.AuditEntries.CountAsync(a => a.EntityType == nameof(Report)));
    }

    // ---------- who may decide ----------

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(Role.Guest, HttpStatusCode.Forbidden)]
    [InlineData(Role.User, HttpStatusCode.Forbidden)]
    public async Task Only_an_administrator_may_decide(Role? role, HttpStatusCode expected)
    {
        var seed = await SeedAsync();
        var token = role is { } r ? (await SignInAsync(r)).Token : null;

        var response = await DecideAsync(token, seed.ReportId, "Confirmed", "komentaras", 0);

        Assert.Equal(expected, response.StatusCode);
        await AssertUntouchedAsync(seed);
    }

    // ---------- one transaction ----------

    [Fact]
    public async Task A_failure_while_writing_the_audit_rolls_everything_back()
    {
        var seed = await SeedAsync();
        var (token, _) = await SignInAsync(Role.Admin);
        await using (var db = _database.CreateContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER \"TR_Test_Fail\" BEFORE INSERT ON \"AuditEntries\" " +
                "BEGIN SELECT RAISE(ABORT, 'simulated failure'); END;");
        }

        var response = await DecideAsync(token, seed.ReportId, "Confirmed", "komentaras", 0);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("simulated failure", await response.Content.ReadAsStringAsync());
        await AssertUntouchedAsync(seed);
    }

    // ---------- helpers ----------

    private sealed record PriceSnapshot(
        long ProductId, long StoreId, int PriceCents, PriceStatus Status, DateTime ObservedAt, DateTime CreatedAt);

    private async Task<PriceSnapshot> SnapshotAsync(long priceEntryId)
    {
        await using var db = _database.CreateContext();
        var p = await db.PriceEntries.AsNoTracking().SingleAsync(x => x.Id == priceEntryId);
        return new PriceSnapshot(p.ProductId, p.StoreId, p.PriceCents, p.Status, p.ObservedAt, p.CreatedAt);
    }

    /// <summary>Report still New, no decision, no audit entry, price still valid.</summary>
    private async Task AssertUntouchedAsync(Seed seed, long version = 0)
    {
        await using var db = _database.CreateContext();
        var report = await db.Reports.AsNoTracking().SingleAsync();
        Assert.Equal(ReportStatus.New, report.Status);
        Assert.Equal(version, report.Version);
        Assert.Null(report.ResolvedAt);
        Assert.Null(report.ResolvedByUserId);
        Assert.Equal(0, await db.ReportDecisions.CountAsync());
        Assert.Equal(0, await db.AuditEntries.CountAsync(a => a.EntityType == nameof(Report)));
        Assert.Equal(PriceStatus.Approved, (await SnapshotAsync(seed.PriceEntryId)).Status);
    }

    private Task<HttpResponseMessage> DecideAsync(
        string? token, long reportId, string? status, string? comment, long? version)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/reports/{reportId}/decision")
        {
            Content = JsonContent.Create(new { status, comment, version }),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    private async Task<T> ReadAsync<T>(string path) =>
        (await _client.GetFromJsonAsync<T>(path, Json))!;

    private async Task<int[]> ComparisonCentsAsync(Seed seed) =>
        (await ReadAsync<JsonElement>($"/api/v1/products/{seed.ProductId}/prices"))
            .GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("priceCents").GetInt32())
            .ToArray();

    private static async Task<ErrorDto> ReadErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!;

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

    /// <summary>One product in one store with an older (1,29) and a newer (1,49) price; the newer is reported.</summary>
    private async Task<Seed> SeedAsync()
    {
        await using var db = _database.CreateContext();
        var city = new City { Name = "Vilnius", NormalizedName = "vilnius" };
        db.Cities.Add(city);
        await db.SaveChangesAsync();
        var store = new Store { CityId = city.Id, Name = "Maxima XX", Address = "Ukmergės g. 282", CreatedAt = Now };
        var product = new Product { Name = "Alus", NormalizedName = "alus", VolumeMl = 500, CreatedAt = Now };
        db.AddRange(store, product);
        await db.SaveChangesAsync();

        PriceEntry Price(int cents, int daysAgo) => new()
        {
            StoreId = store.Id,
            ProductId = product.Id,
            PriceCents = cents,
            Status = PriceStatus.Approved,
            ObservedAt = Now.AddDays(-daysAgo),
            CreatedAt = Now.AddDays(-daysAgo),
        };

        var older = Price(129, 5);
        var newer = Price(149, 1);
        db.PriceEntries.AddRange(older, newer);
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

        return new Seed(report.Id, newer.Id, older.Id, product.Id, store.Id);
    }
}

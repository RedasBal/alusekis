using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alusekis.Api.Api;
using Alusekis.Api.Auth;
using Alusekis.Api.Domain;
using Alusekis.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Tests;

public sealed class AdminReportListTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string ListPath = "/api/v1/admin/reports";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TestDatabase _database = new();
    private readonly FakeClock _clock = new();
    private readonly AuthApiFactory _factory;
    private readonly HttpClient _client;
    private int _users;

    public AdminReportListTests()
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

    // ---------- list ----------

    [Fact]
    public async Task An_empty_list_is_200_with_no_items()
    {
        var token = await SignInAsync(Role.Admin);

        var list = await ListAsync(token);

        Assert.Empty(list.Items);
        Assert.Equal(0, list.Total);
    }

    [Fact]
    public async Task A_report_shows_the_price_product_volume_store_reason_comment_and_time()
    {
        var price = await PriceEntryAsync();
        var id = await ReportAsync(price, ReportStatus.New, Now.AddHours(-2), "Lentynoje kita kaina");
        var token = await SignInAsync(Role.Admin);

        var item = Assert.Single((await ListAsync(token)).Items);

        Assert.Equal(id, item.Id);
        Assert.Equal(ReportStatus.New, item.Status);
        Assert.Equal(ReportReason.WrongPrice, item.Reason);
        Assert.Equal("Lentynoje kita kaina", item.Comment);
        Assert.Equal(Now.AddHours(-2), item.SubmittedAt);
        Assert.Equal(0, item.Version);
        Assert.Equal(price, item.Price.PriceEntryId);
        Assert.Equal(149, item.Price.PriceCents);
        Assert.Equal(PriceStatus.Approved, item.Price.Status);
        Assert.Equal("Alus", item.Product.Name);
        Assert.Equal(500, item.Product.VolumeMl);
        Assert.Equal("Maxima XX", item.Store.Name);
        Assert.Equal("Ukmergės g. 282", item.Store.Address);
        Assert.Null(item.Decision);
    }

    [Theory]
    [InlineData("New", ReportStatus.New)]
    [InlineData("confirmed", ReportStatus.Confirmed)]
    [InlineData("Rejected", ReportStatus.Rejected)]
    public async Task The_list_is_filtered_by_status(string query, ReportStatus expected)
    {
        var price = await PriceEntryAsync();
        foreach (var status in Enum.GetValues<ReportStatus>())
        {
            await ReportAsync(price, status, Now);
        }

        var token = await SignInAsync(Role.Admin);

        var list = await ListAsync(token, "?status=" + query);

        Assert.Equal(1, list.Total);
        Assert.Equal(expected, Assert.Single(list.Items).Status);
    }

    [Fact]
    public async Task Without_a_filter_all_are_listed_newest_first_and_paged()
    {
        var price = await PriceEntryAsync();
        var oldest = await ReportAsync(price, ReportStatus.Rejected, Now.AddDays(-3));
        var newest = await ReportAsync(price, ReportStatus.New, Now.AddDays(-1));
        var middle = await ReportAsync(price, ReportStatus.Confirmed, Now.AddDays(-2));
        var token = await SignInAsync(Role.Admin);

        var first = await ListAsync(token, "?pageSize=2");
        var second = await ListAsync(token, "?pageSize=2&page=2");

        Assert.Equal(3, first.Total);
        Assert.Equal([newest, middle], first.Items.Select(i => i.Id));
        Assert.Equal([oldest], second.Items.Select(i => i.Id));
    }

    [Theory]
    [InlineData("?status=Unknown")]
    [InlineData("?status=")]
    [InlineData("?status=1")]
    [InlineData("?status=New,Rejected")]
    [InlineData("?page=0")]
    [InlineData("?pageSize=101")]
    public async Task Bad_parameters_are_422(string query)
    {
        var token = await SignInAsync(Role.Admin);

        var response = await GetAsync(token, ListPath + query);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationFailed, (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!.Code);
    }

    // ---------- one report ----------

    [Fact]
    public async Task One_report_can_be_read_and_an_unknown_one_is_404()
    {
        var id = await ReportAsync(await PriceEntryAsync(), ReportStatus.New, Now);
        var token = await SignInAsync(Role.Admin);

        var found = await GetAsync(token, $"{ListPath}/{id}");
        var missing = await GetAsync(token, $"{ListPath}/999999");

        Assert.Equal(id, (await found.Content.ReadFromJsonAsync<AdminReportDto>(Json))!.Id);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(ErrorCodes.NotFound, (await missing.Content.ReadFromJsonAsync<ErrorDto>(Json))!.Code);
    }

    // ---------- who may look ----------

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData(Role.Guest, HttpStatusCode.Forbidden)]
    [InlineData(Role.User, HttpStatusCode.Forbidden)]
    public async Task Only_an_administrator_may_see_reports(Role? role, HttpStatusCode expected)
    {
        var id = await ReportAsync(await PriceEntryAsync(), ReportStatus.New, Now);
        var token = role is { } r ? await SignInAsync(r) : null;

        Assert.Equal(expected, (await GetAsync(token, ListPath)).StatusCode);
        Assert.Equal(expected, (await GetAsync(token, $"{ListPath}/{id}")).StatusCode);
    }

    // ---------- the decision table ----------

    [Fact]
    public async Task A_report_can_have_only_one_decision()
    {
        var id = await ReportAsync(await PriceEntryAsync(), ReportStatus.New, Now);
        await DecideInDatabaseAsync(id, ReportStatus.Confirmed, "pirmas");

        await Assert.ThrowsAsync<DbUpdateException>(() => DecideInDatabaseAsync(id, ReportStatus.Rejected, "antras"));
    }

    [Theory]
    [InlineData(ReportStatus.New, "komentaras")]
    [InlineData(ReportStatus.Confirmed, "")]
    public async Task The_database_refuses_a_decision_without_an_outcome_or_a_comment(ReportStatus status, string comment)
    {
        var id = await ReportAsync(await PriceEntryAsync(), ReportStatus.New, Now);

        await Assert.ThrowsAsync<DbUpdateException>(() => DecideInDatabaseAsync(id, status, comment));
    }

    [Fact]
    public async Task Reports_are_indexed_by_status_and_submission_time()
    {
        await using var db = _database.CreateContext();

        var columns = await db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_index_info('IX_Reports_Status_SubmittedAt') ORDER BY seqno")
            .ToListAsync();

        Assert.Equal(["Status", "SubmittedAt"], columns);
    }

    [Fact]
    public async Task An_administrator_who_decided_can_still_delete_the_account()
    {
        var id = await ReportAsync(await PriceEntryAsync(), ReportStatus.Confirmed, Now);
        var token = await SignInAsync(Role.Admin);
        await using (var db = _database.CreateContext())
        {
            var admin = await db.Users.SingleAsync(u => u.Role == Role.Admin);
            await DecideInDatabaseAsync(id, ReportStatus.Confirmed, "gerai", admin.Id);
        }

        var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/auth/account")
        {
            Content = JsonContent.Create(new { password = Password }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var after = _database.CreateContext();
        var decision = await after.ReportDecisions.AsNoTracking().SingleAsync();
        Assert.Null(decision.AdminUserId);
        Assert.Equal("gerai", decision.Comment);
    }

    // ---------- helpers ----------

    private Task<HttpResponseMessage> GetAsync(string? token, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    private async Task<AdminReportsResponse> ListAsync(string token, string query = "")
    {
        var response = await GetAsync(token, ListPath + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminReportsResponse>(Json))!;
    }

    private async Task<string> SignInAsync(Role role)
    {
        var email = $"user{++_users}@example.lt";
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;

        await using var db = _database.CreateContext();
        (await db.Users.SingleAsync(u => u.Id == auth.User.Id)).Role = role;
        await db.SaveChangesAsync();
        return auth.Token;
    }

    private async Task<long> ReportAsync(long priceEntryId, ReportStatus status, DateTime submittedAt, string? comment = null)
    {
        await using var db = _database.CreateContext();
        var report = new Report
        {
            PriceEntryId = priceEntryId,
            Reason = ReportReason.WrongPrice,
            Comment = comment,
            Status = status,
            SubmittedAt = submittedAt,
        };
        db.Reports.Add(report);
        await db.SaveChangesAsync();
        return report.Id;
    }

    private async Task DecideInDatabaseAsync(long reportId, ReportStatus status, string comment, long? adminId = null)
    {
        await using var db = _database.CreateContext();
        db.ReportDecisions.Add(new ReportDecision
        {
            ReportId = reportId,
            Status = status,
            Comment = comment,
            AdminUserId = adminId,
            DecidedAt = Now,
        });
        await db.SaveChangesAsync();
    }

    private async Task<long> PriceEntryAsync()
    {
        await using var db = _database.CreateContext();
        var city = new City { Name = "Vilnius", NormalizedName = "vilnius" };
        db.Cities.Add(city);
        await db.SaveChangesAsync();
        var store = new Store { CityId = city.Id, Name = "Maxima XX", Address = "Ukmergės g. 282", CreatedAt = Now };
        var product = new Product { Name = "Alus", NormalizedName = "alus", VolumeMl = 500, CreatedAt = Now };
        db.AddRange(store, product);
        await db.SaveChangesAsync();
        var price = new PriceEntry
        {
            StoreId = store.Id,
            ProductId = product.Id,
            PriceCents = 149,
            Status = PriceStatus.Approved,
            ObservedAt = Now.AddDays(-1),
            CreatedAt = Now.AddDays(-1),
        };
        db.PriceEntries.Add(price);
        await db.SaveChangesAsync();
        return price.Id;
    }
}

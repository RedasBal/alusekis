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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alusekis.Api.Tests;

public sealed class AdminAccessTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string AdminEmail = "admin@alusekis.local";
    private const string StatusPath = "/api/v1/admin/status";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TestDatabase _database = new();
    private readonly FakeClock _clock = new();
    private readonly AuthApiFactory _factory;
    private readonly HttpClient _client;

    public AdminAccessTests()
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

    // ---------- who may use /api/v1/admin ----------

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-real-token")]
    public async Task Without_signing_in_the_answer_is_401(string? token)
    {
        var response = await GetStatusAsync(token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!;
        Assert.Equal(ErrorCodes.Unauthorized, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.RequestId));
    }

    [Theory]
    [InlineData(Role.User)]
    [InlineData(Role.Guest)]
    public async Task Any_other_role_is_403(Role role)
    {
        var token = await SignInAsync("jonas@example.lt", role);

        var response = await GetStatusAsync(token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ErrorCodes.Forbidden, (await response.Content.ReadFromJsonAsync<ErrorDto>(Json))!.Code);
    }

    [Fact]
    public async Task An_administrator_is_let_in()
    {
        var token = await SignInAsync("boss@example.lt", Role.Admin);

        var response = await GetStatusAsync(token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_role_comes_from_the_account_not_from_the_request_or_the_old_session()
    {
        var token = await SignInAsync("boss@example.lt", Role.Admin);
        await SetRoleAsync("boss@example.lt", Role.User);

        var request = new HttpRequestMessage(HttpMethod.Get, StatusPath + "?role=Admin");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Role", "Admin");
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void Every_admin_route_requires_the_admin_policy()
    {
        var prefix = ApiPipeline.RoutePrefix + AdminEndpoints.Prefix;
        var routes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => ("/" + e.RoutePattern.RawText!.TrimStart('/')).StartsWith(prefix, StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(routes);
        Assert.All(routes, route =>
        {
            Assert.Contains(route.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == Policies.Admin);
            Assert.Null(route.Metadata.GetMetadata<IAllowAnonymous>());
        });
    }

    // ---------- demonstration administrator ----------

    [Fact]
    public async Task The_demo_administrator_can_sign_in_and_use_the_admin_routes()
    {
        Assert.Equal(DemoAdminResult.Created, await CreateAdminAsync(AdminEmail, Password));

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email = AdminEmail, password = Password });
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!;

        Assert.Equal(Role.Admin, auth.User.Role);
        Assert.Equal(HttpStatusCode.OK, (await GetStatusAsync(auth.Token)).StatusCode);
        await using var db = _database.CreateContext();
        Assert.NotEqual(Password, (await db.Users.AsNoTracking().SingleAsync()).PasswordHash);
        Assert.Equal(AuditActions.AdminCreated, (await db.AuditEntries.AsNoTracking().SingleAsync()).Action);
    }

    [Fact]
    public async Task Running_it_again_creates_no_duplicate_and_keeps_the_password()
    {
        await CreateAdminAsync(AdminEmail, Password);
        var hash = await PasswordHashAsync(AdminEmail);

        var again = await CreateAdminAsync("  ADMIN@alusekis.local ", "another long password");

        Assert.Equal(DemoAdminResult.AlreadyExists, again);
        Assert.Equal(hash, await PasswordHashAsync(AdminEmail));
        await using var db = _database.CreateContext();
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Equal(1, await db.AuditEntries.CountAsync());
    }

    [Fact]
    public async Task An_ordinary_account_with_that_address_is_not_promoted()
    {
        await SignInAsync(AdminEmail, Role.User);

        var result = await CreateAdminAsync(AdminEmail, Password);

        Assert.Equal(DemoAdminResult.EmailTaken, result);
        await using var db = _database.CreateContext();
        Assert.Equal(Role.User, (await db.Users.AsNoTracking().SingleAsync()).Role);
    }

    [Theory]
    [InlineData(AdminEmail, null, DemoAdminResult.PasswordInvalid)]
    [InlineData(AdminEmail, "", DemoAdminResult.PasswordInvalid)]
    [InlineData(AdminEmail, "short", DemoAdminResult.PasswordInvalid)]
    [InlineData("not-an-address", Password, DemoAdminResult.EmailInvalid)]
    public async Task Bad_configuration_creates_nothing(string email, string? password, DemoAdminResult expected)
    {
        Assert.Equal(expected, await CreateAdminAsync(email, password));

        await using var db = _database.CreateContext();
        Assert.Equal(0, await db.Users.CountAsync());
    }

    // ---------- helpers ----------

    private Task<HttpResponseMessage> GetStatusAsync(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, StatusPath);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    private async Task<string> SignInAsync(string email, Role role)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        await SetRoleAsync(email, role);
        return auth.Token;
    }

    private async Task SetRoleAsync(string email, Role role)
    {
        await using var db = _database.CreateContext();
        var user = await db.Users.SingleAsync(u => u.Email == email);
        user.Role = role;
        await db.SaveChangesAsync();
    }

    private async Task<DemoAdminResult> CreateAdminAsync(string email, string? password)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DemoAdminSeeder>().CreateAsync(email, password);
    }

    private async Task<string?> PasswordHashAsync(string email)
    {
        await using var db = _database.CreateContext();
        return (await db.Users.AsNoTracking().SingleAsync(u => u.Email == email)).PasswordHash;
    }
}

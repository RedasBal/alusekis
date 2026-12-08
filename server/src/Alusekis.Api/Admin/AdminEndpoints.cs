using Alusekis.Api.Auth;
using Alusekis.Api.Products;
using Alusekis.Api.Reports;
using Alusekis.Api.Stores;

namespace Alusekis.Api.Admin;

public sealed record AdminStatusResponse(string Status);

/// <summary>
/// Everything under <c>/api/v1/admin</c>. The policy is set once on the group, so a route added
/// here is for administrators only: 401 when not signed in, 403 for every other role.
/// The role comes from the account in the database, never from the request.
/// </summary>
public static class AdminEndpoints
{
    public const string Prefix = "/admin";

    public static RouteGroupBuilder MapAdmin(this RouteGroupBuilder v1)
    {
        var admin = v1.MapGroup(Prefix).RequireAuthorization(Policies.Admin);

        admin.MapGet("/status", () => Results.Ok(new AdminStatusResponse("ok")));
        admin.MapAdminReports();
        admin.MapAdminStores();
        admin.MapAdminProducts();
        admin.MapAdminMerges();

        return v1;
    }
}

using Alusekis.Api.Auth;
using Alusekis.Api.Configuration;

namespace Alusekis.Api.Seeding;

/// <summary>
/// CLI mode: <c>dotnet run --project src/Alusekis.Api -- seed-admin</c>.
/// The password is read from configuration (<c>DemoAdmin__Password</c>); it has no default and is
/// never printed.
/// </summary>
public static class SeedAdminCommand
{
    public const string Name = "seed-admin";
    public const string EmailKey = "DemoAdmin:Email";
    public const string PasswordKey = "DemoAdmin:Password";
    public const string DefaultEmail = "admin@alusekis.local";

    public static bool IsRequested(string[] args) =>
        args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(
        IServiceProvider services, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        await services.PrepareDatabaseAsync(forceMigrate: true);

        var configured = configuration[EmailKey];
        var email = string.IsNullOrWhiteSpace(configured) ? DefaultEmail : configured;

        await using var scope = services.CreateAsyncScope();
        var seeder = scope.ServiceProvider.GetRequiredService<DemoAdminSeeder>();

        var result = await seeder.CreateAsync(email, configuration[PasswordKey], cancellationToken);

        var message = result switch
        {
            DemoAdminResult.Created => $"Administrator {email} created.",
            DemoAdminResult.AlreadyExists => $"Administrator {email} already exists; nothing was changed.",
            DemoAdminResult.EmailTaken =>
                $"Not created: {email} belongs to an ordinary account. Set DemoAdmin__Email to another address.",
            DemoAdminResult.EmailInvalid => "Not created: DemoAdmin__Email is not a valid e-mail address.",
            _ => $"Not created: set DemoAdmin__Password to {AuthRules.MinPasswordLength}-" +
                $"{AuthRules.MaxPasswordLength} characters and run the command again.",
        };

        var succeeded = result is DemoAdminResult.Created or DemoAdminResult.AlreadyExists;
        (succeeded ? Console.Out : Console.Error).WriteLine(message);
        return succeeded ? 0 : 1;
    }
}

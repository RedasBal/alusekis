using Alusekis.Api.Auth;
using Alusekis.Api.Data;
using Alusekis.Api.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Alusekis.Api.Seeding;

public enum DemoAdminResult
{
    Created,

    /// <summary>The address already belongs to an administrator: nothing is changed.</summary>
    AlreadyExists,

    /// <summary>The address belongs to a non-administrator account, which is never promoted.</summary>
    EmailTaken,

    EmailInvalid,
    PasswordInvalid,
}

/// <summary>
/// Creates the demonstration administrator. Safe to run repeatedly: an existing administrator is
/// left as it is (password included). An ordinary account is not promoted, because whoever
/// registered that address first would get administrator rights.
/// </summary>
public sealed class DemoAdminSeeder(AppDbContext db, IPasswordHasher<User> hasher, TimeProvider clock)
{
    public async Task<DemoAdminResult> CreateAsync(
        string? email, string? password, CancellationToken cancellationToken = default)
    {
        if (!AuthRules.TryNormalizeEmail(email, out var normalized))
        {
            return DemoAdminResult.EmailInvalid;
        }

        var existing = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, cancellationToken);
        if (existing is not null)
        {
            return existing.Role == Role.Admin ? DemoAdminResult.AlreadyExists : DemoAdminResult.EmailTaken;
        }

        if (!AuthRules.IsValidPassword(password))
        {
            return DemoAdminResult.PasswordInvalid;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var admin = new User
        {
            Email = email!.Trim(),
            NormalizedEmail = normalized,
            DisplayName = "Administratorius",
            Role = Role.Admin,
            CreatedAt = now,
        };
        admin.PasswordHash = hasher.HashPassword(admin, password!);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Users.Add(admin);
        await db.SaveChangesAsync(cancellationToken);
        db.AuditEntries.Add(new AuditEntry
        {
            ActorUserId = null, // system action
            Action = AuditActions.AdminCreated,
            EntityType = nameof(User),
            EntityId = admin.Id,
            CreatedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return DemoAdminResult.Created;
    }
}

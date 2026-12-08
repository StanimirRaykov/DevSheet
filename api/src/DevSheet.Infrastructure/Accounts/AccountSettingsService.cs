using System.Text.Json.Serialization;
using DevSheet.Application.Career;
using DevSheet.Domain;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Career;
using DevSheet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Infrastructure.Accounts;

public record AccountView(string DisplayName, string? Email, string? AvatarUrl);

/// <summary>PATCH body: a null field is left unchanged. An empty email removes it.</summary>
public record AccountInput(string? DisplayName, string? Email);

public record PublicPageView(string Slug, bool IsPublished, bool ShowEmail, bool ShowLocation, bool AllowCvDownload, bool ShowPhone);

/// <summary>PATCH body: a null field is left unchanged.</summary>
public record PublicPageInput(bool? IsPublished, bool? ShowEmail, bool? ShowLocation, bool? AllowCvDownload = null, bool? ShowPhone = null);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SlugStatus { Available, Current, Invalid, Reserved, Taken, Held }

/// <summary>
/// The answer to "can I use this address?". <see cref="Slug"/> is the cleaned-up form (trimmed, lowercase), which is
/// what would be saved. <see cref="Message"/> explains a refusal in words the settings page shows as is.
/// </summary>
public record SlugCheck(string Slug, SlugStatus Status, string? Message)
{
    public bool Available => Status is SlugStatus.Available or SlugStatus.Current;
}

/// <summary>The account owner's own settings: name and contact email, public address and visibility, deletion.</summary>
public class AccountSettingsService(AppDbContext db)
{
    public const int DisplayNameMax = 80;

    public async Task<AccountView> GetAsync(Guid userId, CancellationToken ct = default) =>
        await db.Users.Where(u => u.Id == userId)
            .Select(u => new AccountView(u.DisplayName, u.Email, u.AvatarUrl)).FirstAsync(ct);

    public async Task<Result<AccountView>> UpdateAsync(Guid userId, AccountInput input, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input.DisplayName?.Trim();
        if (name is not null)
        {
            if (name.Length == 0) errors["displayName"] = ["Enter the name people should see."];
            else if (name.Length > DisplayNameMax) errors["displayName"] = [$"Must be at most {DisplayNameMax} characters."];
        }
        var email = input.Email?.Trim();
        if (email is { Length: > 0 })
        {
            if (email.Length > CareerValidator.EmailMax) errors["email"] = [$"Must be at most {CareerValidator.EmailMax} characters."];
            else if (!CareerValidator.IsEmail(email)) errors["email"] = ["Must be a valid email address."];
        }
        if (errors.Count > 0) return Result<AccountView>.Invalid(errors);

        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        if (name is not null) user.DisplayName = name;
        if (email is not null) user.Email = email.Length > 0 ? email : null;
        await db.SaveChangesAsync(ct);
        return Result<AccountView>.Ok(new AccountView(user.DisplayName, user.Email, user.AvatarUrl));
    }

    public async Task<SlugCheck> CheckSlugAsync(Guid userId, string? requested, CancellationToken ct = default)
    {
        var slug = (requested ?? "").Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Id == userId && u.Slug == slug, ct))
            return new(slug, SlugStatus.Current, null);
        if (ReservedSlugs.IsReserved(slug))
            return new(slug, SlugStatus.Reserved, "That address is used by DevSheet itself. Choose another.");
        if (!SlugRules.IsValid(slug))
            return new(slug, SlugStatus.Invalid,
                $"Use {SlugRules.MinLength}-{SlugRules.MaxLength} lowercase letters, digits and hyphens, not starting or ending with a hyphen.");
        if (await db.Users.AnyAsync(u => u.Slug == slug, ct))
            return new(slug, SlugStatus.Taken, "Someone already uses that address.");
        if (await IsHeldAsync(db, slug, userId, ct))
            return new(slug, SlugStatus.Held, "That address was in use recently. It frees up 90 days after it was released.");
        return new(slug, SlugStatus.Available, null);
    }

    /// <summary>
    /// True when <paramref name="slug"/> was released less than <see cref="SlugHistory.Cooldown"/> ago by someone
    /// other than <paramref name="userId"/> (or by a deleted account). The one who released it may take it back.
    /// </summary>
    public static Task<bool> IsHeldAsync(AppDbContext db, string slug, Guid? userId, CancellationToken ct)
    {
        var since = DateTime.UtcNow - SlugHistory.Cooldown;
        return db.SlugHistory.AnyAsync(h => h.Slug == slug && h.ReleasedAt > since && (h.UserId == null || h.UserId != userId), ct);
    }

    /// <summary>Records that <paramref name="slug"/> was just released by <paramref name="userId"/> (null: a deleted account).</summary>
    private async Task ReleaseAsync(string slug, Guid? userId, CancellationToken ct)
    {
        var row = await db.SlugHistory.FirstOrDefaultAsync(h => h.Slug == slug, ct);
        if (row is null) db.SlugHistory.Add(row = new SlugHistory { Slug = slug });
        row.UserId = userId;
        row.ReleasedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Moves the public page to a new address. The old address goes into <see cref="SlugHistory"/>: it keeps sending
    /// visitors here, and nobody else may take it for <see cref="SlugHistory.Cooldown"/>.
    /// The database's unique index settles a race with another user taking the same slug.
    /// </summary>
    public async Task<SlugCheck> ChangeSlugAsync(Guid userId, string? requested, CancellationToken ct = default)
    {
        var check = await CheckSlugAsync(userId, requested, ct);
        if (check.Status != SlugStatus.Available) return check;

        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        await ReleaseAsync(user.Slug, userId, ct);
        user.Slug = check.Slug;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return check with { Status = SlugStatus.Taken, Message = "Someone already uses that address." };
        }
        return check with { Status = SlugStatus.Current };
    }

    public async Task<PublicPageView> GetPublicPageAsync(Guid userId, CancellationToken ct = default) =>
        await db.Users.Where(u => u.Id == userId)
            .Select(u => new PublicPageView(u.Slug, u.IsPublished,
                u.Profile != null && u.Profile.ShowEmailPublicly, u.Profile != null && u.Profile.ShowLocationPublicly,
                u.Profile != null && u.Profile.AllowPublicCvDownload, u.Profile != null && u.Profile.ShowPhonePublicly))
            .FirstAsync(ct);

    public async Task<PublicPageView> UpdatePublicPageAsync(Guid userId, PublicPageInput input, CancellationToken ct = default)
    {
        var user = await db.Users.Include(u => u.Profile).FirstAsync(u => u.Id == userId, ct);
        if (input.IsPublished is { } published) user.IsPublished = published;
        if (input.ShowEmail is not null || input.ShowLocation is not null || input.AllowCvDownload is not null || input.ShowPhone is not null)
        {
            // The switches live on the profile; an empty one is created the first time they are used.
            if (user.Profile is null) db.Profiles.Add(user.Profile = new Profile { UserId = userId });
            if (input.ShowEmail is { } showEmail) user.Profile.ShowEmailPublicly = showEmail;
            if (input.ShowLocation is { } showLocation) user.Profile.ShowLocationPublicly = showLocation;
            if (input.AllowCvDownload is { } allowCv) user.Profile.AllowPublicCvDownload = allowCv;
            if (input.ShowPhone is { } showPhone) user.Profile.ShowPhonePublicly = showPhone;
        }
        await db.SaveChangesAsync(ct);
        return new PublicPageView(user.Slug, user.IsPublished,
            user.Profile?.ShowEmailPublicly ?? false, user.Profile?.ShowLocationPublicly ?? false,
            user.Profile?.AllowPublicCvDownload ?? false, user.Profile?.ShowPhonePublicly ?? false);
    }

    /// <summary>
    /// Deletes the account and everything it owns, in one transaction. Projects go first because they point at
    /// repositories without a cascade; the rest (logins, GitHub connection and its token, profile, repositories,
    /// work history, education, languages, certifications, account skills) cascades from the user row. Nothing is revoked at
    /// GitHub or Google: the stored token is simply gone. Its current and old addresses stay held for
    /// <see cref="SlugHistory.Cooldown"/> with no redirect, so nobody can pose as the person who left.
    /// Returns false when there was no such account.
    /// </summary>
    public async Task<bool> DeleteAsync(Guid userId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var slug = await db.Users.Where(u => u.Id == userId).Select(u => u.Slug).FirstOrDefaultAsync(ct);
        if (slug is not null)
        {
            await db.SlugHistory.Where(h => h.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(h => h.UserId, (Guid?)null), ct);
            await ReleaseAsync(slug, null, ct);
            await db.SaveChangesAsync(ct);
        }
        await db.Projects.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct); // project skills cascade
        var deleted = await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return deleted > 0;
    }
}

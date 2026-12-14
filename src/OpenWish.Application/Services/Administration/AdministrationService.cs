using System.Collections.Concurrent;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services.Administration;

public sealed class AdministrationService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IOptions<OpenWishSettings> settings,
    IAppEmailSender emailSender,
    IAppVersionService versionService,
    ILogger<AdministrationService> logger,
    TimeProvider? timeProvider = null) : IAdministrationService
{
    public const int MaxPageSize = 100;
    public static readonly TimeSpan TestEmailInterval = TimeSpan.FromSeconds(30);

    // One test message per administrator at a time, so the button can't be used to flood an inbox or the SMTP relay.
    private static readonly ConcurrentDictionary<string, DateTimeOffset> _lastTestEmail = new(StringComparer.Ordinal);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private string[] ConfiguredEmails => AdministratorDirectory.ConfiguredEmails(settings.Value);

    public async Task<bool> IsAdministratorAsync(string? userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return false;
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await AdministratorDirectory.GetSourceAsync(context, userId, ConfiguredEmails, cancellationToken) != AdministratorSource.None;
    }

    public async Task<AdminOverviewModel> GetOverviewAsync(string callerUserId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await DemandAdministratorAsync(context, callerUserId, cancellationToken);

        var email = settings.Value.EmailConfig;
        return new AdminOverviewModel
        {
            AppVersion = versionService.GetAppVersion(),
            AccountCount = await context.Users.CountAsync(cancellationToken),
            AdministratorCount = await AdministratorDirectory.Administrators(context, ConfiguredEmails).CountAsync(cancellationToken),
            RegistrationMode = await RegistrationPolicyService.ReadModeAsync(context, cancellationToken),
            Database = await GetDatabaseStatusAsync(context, cancellationToken),
            Email = new AdminEmailStatus
            {
                IsConfigured = IsEmailConfigured,
                Host = NullIfBlank(email?.SmtpHost),
                Port = IsEmailConfigured ? email?.SmtpPort : null,
                FromAddress = NullIfBlank(email?.SmtpFrom)
            }
        };
    }

    public async Task<AdminUserPage> GetUsersAsync(string callerUserId, string? search, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await DemandAdministratorAsync(context, callerUserId, cancellationToken);

        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        IQueryable<ApplicationUser> query = context.Users.AsNoTracking();
        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var normalized = term.ToUpperInvariant();
            query = query.Where(user =>
                (user.NormalizedEmail != null && user.NormalizedEmail.Contains(normalized)) ||
                (user.NormalizedUserName != null && user.NormalizedUserName.Contains(normalized)));
        }

        var total = await query.CountAsync(cancellationToken);
        var pageCount = Math.Max(1, (total + pageSize - 1) / pageSize);
        page = Math.Clamp(page, 1, pageCount);

        var users = await query
            .OrderBy(user => user.NormalizedEmail ?? user.NormalizedUserName)
            .ThenBy(user => user.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(user => new
            {
                user.Id,
                user.UserName,
                user.Email,
                user.NormalizedEmail,
                user.EmailConfirmed,
                user.TwoFactorEnabled,
                user.LockoutEnd,
                HasPassword = user.PasswordHash != null
            })
            .ToListAsync(cancellationToken);

        var ids = users.Select(user => user.Id).ToArray();
        var granted = await AdministratorDirectory.GrantedAdministratorIds(context)
            .Where(id => ids.Contains(id))
            .ToListAsync(cancellationToken);
        var logins = await context.UserLogins.AsNoTracking()
            .Where(login => ids.Contains(login.UserId))
            .Select(login => new { login.UserId, Name = login.ProviderDisplayName ?? login.LoginProvider })
            .ToListAsync(cancellationToken);

        var configured = ConfiguredEmails;
        var now = _timeProvider.GetUtcNow();
        var models = users.Select(user => new AdminUserModel
        {
            Id = user.Id,
            DisplayName = PublicDisplayName.ForAccount(user.UserName ?? user.Email),
            Email = user.Email,
            EmailConfirmed = user.EmailConfirmed,
            TwoFactorEnabled = user.TwoFactorEnabled,
            IsLockedOut = user.LockoutEnd > now,
            HasPassword = user.HasPassword,
            ExternalSignIns = [.. logins.Where(login => login.UserId == user.Id).Select(login => login.Name).Distinct().Order()],
            Administrator = user.EmailConfirmed && user.NormalizedEmail is not null && configured.Contains(user.NormalizedEmail)
                ? AdministratorSource.Configuration
                : granted.Contains(user.Id) ? AdministratorSource.Granted : AdministratorSource.None,
            IsCurrentUser = user.Id == callerUserId
        }).ToList();

        return new AdminUserPage(models, total, page, pageSize);
    }

    public async Task<AdministratorChangeResult> SetAdministratorAsync(string callerUserId, string targetUserId, bool isAdministrator,
        CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await DemandAdministratorAsync(context, callerUserId, cancellationToken);

        var target = await context.Users.AsNoTracking()
            .Where(user => user.Id == targetUserId)
            .Select(user => new { user.Id, user.EmailConfirmed })
            .FirstOrDefaultAsync(cancellationToken);
        if (target is null)
        {
            return AdministratorChangeResult.UserNotFound;
        }

        var configured = ConfiguredEmails;
        var source = await AdministratorDirectory.GetSourceAsync(context, target.Id, configured, cancellationToken);
        if (source == AdministratorSource.Configuration)
        {
            return AdministratorChangeResult.SetByConfiguration;
        }

        var roleId = await AdministratorDirectory.EnsureRoleAsync(context, cancellationToken);
        if (isAdministrator)
        {
            if (source == AdministratorSource.Granted)
            {
                return AdministratorChangeResult.Unchanged;
            }

            if (!target.EmailConfirmed)
            {
                return AdministratorChangeResult.EmailNotConfirmed;
            }

            context.UserRoles.Add(new IdentityUserRole<string> { UserId = target.Id, RoleId = roleId });
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Another administrator granted the same access at the same moment.
                return AdministratorChangeResult.Unchanged;
            }

            logger.LogInformation("An administrator granted administrator access to another account.");
            return AdministratorChangeResult.Changed;
        }

        if (source == AdministratorSource.None)
        {
            return AdministratorChangeResult.Unchanged;
        }

        var remaining = await AdministratorDirectory.Administrators(context, configured)
            .CountAsync(user => user.Id != target.Id, cancellationToken);
        if (remaining == 0)
        {
            return AdministratorChangeResult.LastAdministrator;
        }

        context.UserRoles.RemoveRange(await context.UserRoles
            .Where(userRole => userRole.UserId == target.Id && userRole.RoleId == roleId)
            .ToListAsync(cancellationToken));
        await context.SaveChangesAsync(cancellationToken);

        // Two administrators removing each other at the same moment could both pass the check above. Recount
        // afterwards and restore this one if the server would otherwise be left without an administrator.
        if (!await AdministratorDirectory.Administrators(context, configured).AnyAsync(cancellationToken))
        {
            context.UserRoles.Add(new IdentityUserRole<string> { UserId = target.Id, RoleId = roleId });
            await context.SaveChangesAsync(cancellationToken);
            return AdministratorChangeResult.LastAdministrator;
        }

        logger.LogInformation("An administrator removed administrator access from an account.");
        return AdministratorChangeResult.Changed;
    }

    public async Task<RegistrationMode> GetRegistrationModeAsync(string callerUserId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await DemandAdministratorAsync(context, callerUserId, cancellationToken);
        return await RegistrationPolicyService.ReadModeAsync(context, cancellationToken);
    }

    public async Task SetRegistrationModeAsync(string callerUserId, RegistrationMode mode, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Choose open, invite-only, or closed registration.");
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await DemandAdministratorAsync(context, callerUserId, cancellationToken);

        var row = await context.InstanceSettings.FirstOrDefaultAsync(setting => setting.Id == InstanceSettings.SingletonId, cancellationToken);
        if (row is null)
        {
            row = new InstanceSettings();
            context.InstanceSettings.Add(row);
        }

        row.RegistrationMode = mode.ToString();
        row.UpdatedOn = _timeProvider.GetUtcNow();
        row.UpdatedByUserId = callerUserId;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (context.Entry(row).State == EntityState.Added)
        {
            // Another administrator created the row at the same moment; apply this choice on top of theirs.
            context.Entry(row).State = EntityState.Detached;
            await context.InstanceSettings
                .Where(setting => setting.Id == InstanceSettings.SingletonId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(setting => setting.RegistrationMode, mode.ToString())
                    .SetProperty(setting => setting.UpdatedOn, _timeProvider.GetUtcNow())
                    .SetProperty(setting => setting.UpdatedByUserId, callerUserId), cancellationToken);
        }

        logger.LogInformation("Registration mode changed to {RegistrationMode}.", mode);
    }

    public async Task<AdminTestEmailResult> SendTestEmailAsync(string callerUserId, CancellationToken cancellationToken = default)
    {
        string? address;
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            await DemandAdministratorAsync(context, callerUserId, cancellationToken);
            address = await context.Users.AsNoTracking()
                .Where(user => user.Id == callerUserId && user.EmailConfirmed)
                .Select(user => user.Email)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (!IsEmailConfigured)
        {
            return AdminTestEmailResult.NotConfigured;
        }

        if (string.IsNullOrWhiteSpace(address))
        {
            return AdminTestEmailResult.NoConfirmedAddress;
        }

        var now = _timeProvider.GetUtcNow();
        var claimed = false;
        _lastTestEmail.AddOrUpdate(callerUserId,
            _ => { claimed = true; return now; },
            (_, previous) =>
            {
                claimed = now - previous >= TestEmailInterval;
                return claimed ? now : previous;
            });
        if (!claimed)
        {
            return AdminTestEmailResult.TooSoon;
        }

        var sent = await emailSender.SendOperatorTestEmailAsync(address, settings.Value.BaseUri);
        if (!sent)
        {
            logger.LogWarning("The operator console test email could not be sent.");
            return AdminTestEmailResult.Failed;
        }

        logger.LogInformation("The operator console test email was handed to the mail server.");
        return AdminTestEmailResult.Sent;
    }

    private bool IsEmailConfigured =>
        !string.IsNullOrWhiteSpace(settings.Value.EmailConfig?.SmtpHost) &&
        !string.IsNullOrWhiteSpace(settings.Value.EmailConfig?.SmtpFrom);

    private async Task DemandAdministratorAsync(ApplicationDbContext context, string callerUserId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(callerUserId) ||
            await AdministratorDirectory.GetSourceAsync(context, callerUserId, ConfiguredEmails, cancellationToken) == AdministratorSource.None)
        {
            throw new UnauthorizedAccessException("Only administrators can use the operator console.");
        }
    }

    private async Task<AdminDatabaseStatus> GetDatabaseStatusAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var startup = settings.Value.OwnDatabaseUpgrades;
        try
        {
            var known = context.Database.GetMigrations().ToList();
            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            var appliedSet = applied.ToHashSet(StringComparer.Ordinal);
            return new AdminDatabaseStatus
            {
                IsAvailable = true,
                AppliedMigrationCount = applied.Count,
                LatestAppliedMigration = applied.LastOrDefault(),
                PendingMigrations = [.. known.Where(id => !appliedSet.Contains(id))],
                AppliesMigrationsAtStartup = startup
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Providers without migrations, or a database that can't be read, report an unknown status instead of failing the page.
            logger.LogWarning(ex, "The database migration status could not be read.");
            return new AdminDatabaseStatus { IsAvailable = false, AppliesMigrationsAtStartup = startup };
        }
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
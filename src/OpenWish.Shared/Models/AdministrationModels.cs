namespace OpenWish.Shared.Models;

/// <summary>Who may create a new account on this server.</summary>
public enum RegistrationMode
{
    /// <summary>Anyone can create an account. The default, and the behavior before the operator console existed.</summary>
    Open,

    /// <summary>Only addresses with a pending friend or event invitation can create an account.</summary>
    InviteOnly,

    /// <summary>No one can create an account. Guests can still join events they were invited to.</summary>
    Closed
}

/// <summary>Registration as an anonymous visitor sees it: the server's mode, and whether this is a brand-new server.</summary>
/// <param name="Mode">The registration mode an administrator chose.</param>
/// <param name="IsFirstRun">No account exists yet, so the next one may always register and becomes the administrator.</param>
public sealed record RegistrationAvailability(RegistrationMode Mode, bool IsFirstRun)
{
    /// <summary>Whether the sign-up form and "create an account" links should appear at all.</summary>
    public bool AcceptsNewAccounts => IsFirstRun || Mode != RegistrationMode.Closed;

    /// <summary>The mode the sign-up form actually enforces.</summary>
    public RegistrationMode EffectiveMode => IsFirstRun ? RegistrationMode.Open : Mode;
}

/// <summary>Why someone is an administrator.</summary>
public enum AdministratorSource
{
    None,

    /// <summary>Granted in the operator console, or as the first account on the server.</summary>
    Granted,

    /// <summary>Listed in <c>OpenWishSettings:Administrators</c>; only the server configuration can remove it.</summary>
    Configuration
}

public sealed record AdminOverviewModel
{
    public required string AppVersion { get; init; }
    public required int AccountCount { get; init; }
    public required int AdministratorCount { get; init; }
    public required RegistrationMode RegistrationMode { get; init; }
    public required AdminDatabaseStatus Database { get; init; }
    public required AdminEmailStatus Email { get; init; }
}

public sealed record AdminDatabaseStatus
{
    /// <summary>Whether the migration history could be read. When false, the other values are unknown.</summary>
    public required bool IsAvailable { get; init; }
    public string? LatestAppliedMigration { get; init; }
    public int AppliedMigrationCount { get; init; }
    public IReadOnlyList<string> PendingMigrations { get; init; } = [];

    /// <summary>Whether OpenWish applies migrations itself at startup (<c>OpenWishSettings:OwnDatabaseUpgrades</c>).</summary>
    public bool AppliesMigrationsAtStartup { get; init; }

    public bool IsUpToDate => IsAvailable && PendingMigrations.Count == 0;
}

public sealed record AdminEmailStatus
{
    public required bool IsConfigured { get; init; }
    public string? Host { get; init; }
    public int? Port { get; init; }
    public string? FromAddress { get; init; }
}

public sealed record AdminUserModel
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string? Email { get; init; }
    public bool EmailConfirmed { get; init; }
    public bool TwoFactorEnabled { get; init; }
    public bool IsLockedOut { get; init; }
    public bool HasPassword { get; init; }
    public IReadOnlyList<string> ExternalSignIns { get; init; } = [];
    public AdministratorSource Administrator { get; init; }
    public bool IsCurrentUser { get; init; }

    public bool IsAdministrator => Administrator != AdministratorSource.None;
}

public sealed record AdminUserPage(IReadOnlyList<AdminUserModel> Users, int TotalCount, int Page, int PageSize)
{
    public int PageCount => TotalCount == 0 ? 1 : (TotalCount + PageSize - 1) / PageSize;
}

public enum AdminTestEmailResult
{
    Sent,
    NotConfigured,
    NoConfirmedAddress,
    Failed,
    TooSoon
}

/// <summary>Result of changing someone's administrator access.</summary>
public enum AdministratorChangeResult
{
    Changed,
    Unchanged,
    UserNotFound,

    /// <summary>Removing this administrator would leave the server without one.</summary>
    LastAdministrator,

    /// <summary>The person is an administrator through server configuration, which the console cannot change.</summary>
    SetByConfiguration,

    /// <summary>Only people with a confirmed email address can become administrators.</summary>
    EmailNotConfirmed
}
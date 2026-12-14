using OpenWish.Shared.Models;

namespace OpenWish.Shared.Services;

/// <summary>
/// The operator console. Every method takes the caller's user ID and refuses non-administrators with
/// <see cref="UnauthorizedAccessException"/>; the console page's policy is not the security boundary.
/// </summary>
public interface IAdministrationService
{
    Task<bool> IsAdministratorAsync(string? userId, CancellationToken cancellationToken = default);

    Task<AdminOverviewModel> GetOverviewAsync(string callerUserId, CancellationToken cancellationToken = default);

    Task<AdminUserPage> GetUsersAsync(string callerUserId, string? search, int page, int pageSize,
        CancellationToken cancellationToken = default);

    Task<AdministratorChangeResult> SetAdministratorAsync(string callerUserId, string targetUserId, bool isAdministrator,
        CancellationToken cancellationToken = default);

    Task<RegistrationMode> GetRegistrationModeAsync(string callerUserId, CancellationToken cancellationToken = default);

    Task SetRegistrationModeAsync(string callerUserId, RegistrationMode mode, CancellationToken cancellationToken = default);

    /// <summary>Sends a test message to the caller's own confirmed address, so the console can't be used to send mail elsewhere.</summary>
    Task<AdminTestEmailResult> SendTestEmailAsync(string callerUserId, CancellationToken cancellationToken = default);
}
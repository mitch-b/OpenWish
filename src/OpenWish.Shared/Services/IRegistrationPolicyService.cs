using OpenWish.Shared.Models;

namespace OpenWish.Shared.Services;

/// <summary>Decides who may create an account under the administrator's registration mode.</summary>
public interface IRegistrationPolicyService
{
    Task<RegistrationAvailability> GetAvailabilityAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a new account may be created for this address now. Invite-only servers accept addresses with a pending
    /// friend or event invitation; email confirmation then proves the person owns the address.
    /// </summary>
    Task<bool> CanRegisterAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>Makes a newly created account the administrator when it is the only account on a server without one.</summary>
    Task<bool> TryGrantFirstRunAdministratorAsync(string userId, CancellationToken cancellationToken = default);
}
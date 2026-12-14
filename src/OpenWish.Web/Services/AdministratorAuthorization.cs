using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using OpenWish.Shared.Services;

namespace OpenWish.Web.Services;

/// <summary>Requires a signed-in administrator, checked against the database on each request.</summary>
public sealed class AdministratorRequirement : IAuthorizationRequirement;

public sealed class AdministratorAuthorizationHandler(IAdministrationService administration)
    : AuthorizationHandler<AdministratorRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdministratorRequirement requirement)
    {
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (context.User.Identity?.IsAuthenticated == true && await administration.IsAdministratorAsync(userId))
        {
            context.Succeed(requirement);
        }
    }
}
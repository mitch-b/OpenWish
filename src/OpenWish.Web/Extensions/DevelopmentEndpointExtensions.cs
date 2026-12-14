using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data.Entities;
using OpenWish.Web.Services;

namespace OpenWish.Web.Extensions;

public static class DevelopmentEndpointExtensions
{
    public static void MapOpenWishDevelopmentEndpoints(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<IOptions<OpenWishSettings>>().Value;
        if (!app.Environment.IsDevelopment() || !settings.EnableDevelopmentLogin)
        {
            return;
        }

        app.MapPost("/auth/dev-login", async (
            string? persona,
            DevelopmentDataSeeder seeder,
            SignInManager<ApplicationUser> signInManager) =>
        {
            var user = await seeder.EnsureUserAsync(persona);
            if (user is null)
            {
                return Results.BadRequest(new { error = "Unknown development persona." });
            }

            await signInManager.SignInAsync(user, isPersistent: false);
            return Results.Ok(new { persona = persona ?? "owner", user.Email });
        })
        .AllowAnonymous()
        .DisableAntiforgery();

        app.MapPost("/auth/dev-login/browser", async (
            string? persona,
            string? returnUrl,
            DevelopmentDataSeeder seeder,
            SignInManager<ApplicationUser> signInManager) =>
        {
            var user = await seeder.EnsureUserAsync(persona);
            if (user is null)
            {
                return Results.BadRequest(new { error = "Unknown development persona." });
            }

            await signInManager.SignInAsync(user, isPersistent: true);
            var destination = IsLocalReturnUrl(returnUrl) ? returnUrl! : "/";
            return Results.LocalRedirect(destination);
        })
        .AllowAnonymous()
        .DisableAntiforgery();

        app.MapPost("/auth/dev-seed", async (
            HttpContext httpContext,
            DevelopmentDataSeeder seeder,
            UserManager<ApplicationUser> userManager,
            CancellationToken cancellationToken) =>
        {
            var owner = await seeder.EnsureUserAsync("owner");
            var currentUserId = userManager.GetUserId(httpContext.User);
            if (owner is null || !string.Equals(currentUserId, owner.Id, StringComparison.Ordinal))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return Results.Ok(await seeder.SeedAsync(cancellationToken));
        })
        .RequireAuthorization()
        .DisableAntiforgery();

        // Purpose-built fixtures for individual browser-verification journeys; the caller acts as the signed-in persona.
        app.MapPost("/auth/dev-seed/{scenario}", async (
            string scenario,
            DevelopmentScenarioRequest request,
            HttpContext httpContext,
            UserManager<ApplicationUser> userManager) =>
        {
            if (!DevelopmentScenarioSeeder.Scenarios.Contains(scenario))
            {
                return Results.NotFound(new { error = "Unknown development scenario." });
            }

            var currentUserId = userManager.GetUserId(httpContext.User);
            if (currentUserId is null)
            {
                return Results.Unauthorized();
            }

            var scenarios = ActivatorUtilities.CreateInstance<DevelopmentScenarioSeeder>(httpContext.RequestServices);
            try
            {
                return Results.Ok(await scenarios.RunAsync(scenario, currentUserId, request));
            }
            catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException or ArgumentException)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        })
        .RequireAuthorization()
        .DisableAntiforgery();
    }

    private static bool IsLocalReturnUrl(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl) &&
        returnUrl.StartsWith("/", StringComparison.Ordinal) &&
        !returnUrl.StartsWith("//", StringComparison.Ordinal) &&
        !returnUrl.StartsWith("/\\", StringComparison.Ordinal);
}
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenWish.Web.Services;

namespace OpenWish.Web.Tests.Integrations;

/// <summary>
/// Stands in for an OAuth provider. A test can choose the identity it returns with the
/// <see cref="ProviderKeyHeader"/>, <see cref="EmailHeader"/>, and <see cref="EmailVerifiedHeader"/> request headers.
/// </summary>
internal sealed class TestExternalLoginHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TestExternalProvider";
    public const string ProviderKey = "mcp-external-user";
    public const string Email = "mcp-external@example.test";
    public const string ProviderKeyHeader = "X-Test-External-Key";
    public const string EmailHeader = "X-Test-External-Email";
    public const string EmailVerifiedHeader = "X-Test-External-Email-Verified";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(AuthenticateResult.NoResult());

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var headers = Request.Headers;
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, headers[ProviderKeyHeader].FirstOrDefault() ?? ProviderKey),
            new Claim(ClaimTypes.Email, headers[EmailHeader].FirstOrDefault() ?? Email),
            new Claim(ExternalAccountLinking.EmailVerifiedClaimType, headers[EmailVerifiedHeader].FirstOrDefault() ?? "true")
        ], SchemeName);
        await Context.SignInAsync(IdentityConstants.ExternalScheme, new ClaimsPrincipal(identity), properties);
        Response.Redirect(properties.RedirectUri!);
    }
}
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using OpenWish.Shared.Localization;

namespace OpenWish.Web.Controllers;

[AllowAnonymous]
public sealed class LanguageController : Controller
{
    [HttpPost("/language")]
    [ValidateAntiForgeryToken]
    public IActionResult SetLanguage([FromForm] string culture, [FromForm] string? returnUrl)
    {
        var supportedCulture = UiText.ResolveCulture(culture);
        if (supportedCulture is null)
        {
            return BadRequest();
        }

        Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(supportedCulture)),
            new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = TimeSpan.FromDays(365)
            });

        if (Request.Headers["X-OpenWish-Language"] == "reload")
        {
            return NoContent();
        }

        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl! : "/");
    }
}
using Microsoft.AspNetCore.Localization;
using OpenWish.Shared.Localization;

namespace OpenWish.Web.Services;

public static class OpenWishLocalization
{
    public static void Configure(RequestLocalizationOptions options)
    {
        options.SetDefaultCulture(UiText.EnglishCulture);
        var supportedCultures = UiText.Languages.Select(language => language.Culture).ToArray();
        options.AddSupportedCultures(supportedCultures);
        options.AddSupportedUICultures(supportedCultures);
        options.RequestCultureProviders =
        [
            new CookieRequestCultureProvider(),
            new CustomRequestCultureProvider(context =>
            {
                var accepted = context.Request.GetTypedHeaders().AcceptLanguage;
                var requested = accepted.Where(language => language.Quality is null or > 0)
                    .OrderByDescending(language => language.Quality ?? 1)
                    .Select(language => UiText.ResolveCulture(language.Value.Value))
                    .FirstOrDefault(culture => culture is not null);
                return Task.FromResult(requested is null ? null : new ProviderCultureResult(requested));
            })
        ];
    }
}
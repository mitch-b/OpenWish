using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Shared.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOpenWishSharedServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<IAppVersionService>(new AppVersionService(configuration["APP_VERSION"] ?? $"{DateTimeOffset.UtcNow.ToLocalTime():yyyy.MM.dd.HHmm}"));
        var configuredCurrency = configuration["OpenWishSettings:DefaultCurrency"];
        var defaultCurrency = string.IsNullOrWhiteSpace(configuredCurrency)
            ? Currencies.Legacy
            : Currencies.Normalize(configuredCurrency) ?? throw new InvalidOperationException("Set OpenWishSettings:DefaultCurrency to a valid ISO 4217 currency code.");
        services.TryAddSingleton(new CurrencySettings(defaultCurrency));
        return services;
    }
}
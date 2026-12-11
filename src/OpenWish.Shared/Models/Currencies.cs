using System.Collections.Frozen;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Models;

public static class Currencies
{
    public const string Legacy = "USD";
    public const decimal MaximumAmount = 999_999_999.9999m;

    // SIX ISO 4217 List One (2026-09-17), entries with a numeric minor-unit exponent.
    // https://www.six-group.com/dam/download/financial-information/data-center/iso-currrency/lists/list-one.xml
    private static readonly FrozenDictionary<string, int> _minorUnits = new[]
    {
        (0, "BIF CLP DJF GNF ISK JPY KMF KRW PYG RWF UGX UYI VND VUV XAF XOF XPF"),
        (2, "AED AFN ALL AMD AOA ARS AUD AWG AZN BAM BBD BDT BMD BND BOB BOV BRL BSD BTN BWP BYN BZD CAD CDF CHE CHF CHW CNY COP COU CRC CUP CVE CZK DKK DOP DZD " +
            "EGP ERN ETB EUR FJD FKP GBP GEL GHS GIP GMD GTQ GYD HKD HNL HTG HUF IDR ILS INR IRR JMD KES KGS KHR KPW KYD KZT LAK LBP LKR LRD LSL MAD MDL MGA MKD MMK " +
            "MNT MOP MRU MUR MVR MWK MXN MXV MYR MZN NAD NGN NIO NOK NPR NZD PAB PEN PGK PHP PKR PLN QAR RON RSD RUB SAR SBD SCR SDG SEK SGD SHP SLE SOS SRD SSP STN " +
            "SVC SYP SZL THB TJS TMT TOP TRY TTD TWD TZS UAH USD USN UYU UZS VED VES WST XAD XCD XCG YER ZAR ZMW ZWG"),
        (3, "BHD IQD JOD KWD LYD OMR TND"),
        (4, "CLF UYW")
    }.SelectMany(group => group.Item2.Split(' ').Select(code => (Code: code, Digits: group.Item1)))
        .ToFrozenDictionary(entry => entry.Code, entry => entry.Digits, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Codes { get; } = _minorUnits.Keys.Order(StringComparer.Ordinal).ToArray();

    public static string? Normalize(string? code)
    {
        var trimmed = code?.Trim();
        return trimmed is { Length: 3 } && _minorUnits.ContainsKey(trimmed) ? trimmed.ToUpperInvariant() : null;
    }

    public static string Stored(string? code) => string.IsNullOrEmpty(code) ? Legacy : code;

    public static int Digits(string? code) => code is not null && _minorUnits.TryGetValue(code, out var digits) ? digits : 2;

    public static string Step(string? code)
    {
        var digits = Digits(code);
        return digits == 0 ? "1" : "0." + new string('0', digits - 1) + "1";
    }

    public static decimal Round(decimal amount, string? code) =>
        decimal.Round(amount, Digits(code), MidpointRounding.AwayFromZero);

    public static string? Save(decimal? amount, string? selected, string fallback)
    {
        var code = string.IsNullOrWhiteSpace(selected) ? fallback :
            Normalize(selected) ?? throw new ArgumentException(UiText.Get("Web.PriceCurrencyInvalid"), nameof(selected));

        if (amount is null)
        {
            return null;
        }

        if (amount < 0)
        {
            throw new ArgumentException(UiText.Get("Web.PriceNegative"), nameof(amount));
        }

        if (amount > MaximumAmount)
        {
            throw new ArgumentException(UiText.Get("Web.PriceTooHigh"), nameof(amount));
        }

        if (Round(amount.Value, code) != amount.Value)
        {
            throw new ArgumentException(code == Legacy
                ? UiText.Get("Web.PriceDecimalPlaces")
                : UiText.Get("Web.CurrencyDecimalPlaces", code, Digits(code)), nameof(amount));
        }

        return code;
    }
}

public sealed record CurrencySettings(string DefaultCurrency);

public sealed record CurrencyTotal(string Currency, decimal Amount)
{
    public static IReadOnlyList<CurrencyTotal> Sum(IEnumerable<(decimal? Amount, string? Currency)> values) =>
        values.Where(value => value.Amount.HasValue)
            .GroupBy(value => Currencies.Stored(value.Currency), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new CurrencyTotal(group.Key, group.Sum(value => value.Amount!.Value)))
            .ToArray();

    public static decimal For(IEnumerable<CurrencyTotal> totals, string? currency) =>
        totals.FirstOrDefault(total => total.Currency == Currencies.Stored(currency))?.Amount ?? 0m;
}
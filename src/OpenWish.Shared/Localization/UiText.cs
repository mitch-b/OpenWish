using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;
using OpenWish.Shared.Models;

namespace OpenWish.Shared.Localization;

/// <summary>
/// A supported interface language. <paramref name="PluralForm"/> maps a count to the resource-key
/// suffix ("One", "Few", "Many", or "Other") whose wording that language uses for the count.
/// </summary>
public sealed record UiLanguage(string Tag, string Culture, string NativeName, Func<long, string> PluralForm)
{
    /// <summary>The web app manifest for this language: manifest.webmanifest or manifest.{Tag}.webmanifest.</summary>
    public string ManifestPath => ReferenceEquals(this, UiText.DefaultLanguage) ? "manifest.webmanifest" : $"manifest.{Tag}.webmanifest";
}

public static class UiText
{
    public const string EnglishCulture = "en-US";

    // To add a language, add Strings.{tag}.resx with every key from Strings.resx, a
    // wwwroot/manifest.{tag}.webmanifest, an offline.html section, and an entry here.
    public static IReadOnlyList<UiLanguage> Languages { get; } =
    [
        new("en", EnglishCulture, "English", PluralRules.OneOther),
        new("uk", "uk-UA", "Українська", PluralRules.EastSlavic)
    ];

    public static UiLanguage DefaultLanguage => Languages[0];

    private static readonly ResourceManager _resources = new("OpenWish.Shared.Localization.Strings", typeof(UiText).Assembly);
    private static readonly ConcurrentDictionary<string, NumberFormatInfo> _dollarFormats = new();

    public static UiLanguage CurrentLanguage => FindLanguage(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? DefaultLanguage;

    public static string Language => CurrentLanguage.Tag;

    public static string? ResolveCulture(string? language)
    {
        var separator = language?.IndexOf('-') ?? -1;
        var primaryLanguage = separator < 0 ? language : language![..separator];
        return FindLanguage(primaryLanguage)?.Culture;
    }

    private static UiLanguage? FindLanguage(string? tag) =>
        Languages.FirstOrDefault(language => string.Equals(language.Tag, tag, StringComparison.OrdinalIgnoreCase));

    public static string? Find(string key) => _resources.GetString(key, CultureInfo.CurrentUICulture);

    public static string Get(string key) => Find(key) ?? key;

    public static string Get(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    public static string? FindEnglish(string key) => _resources.GetString(key, CultureInfo.InvariantCulture);

    public static string EventParticipantRole(string role) => Find($"Event.Role.{role}") ?? role;

    public static string EventParticipantStatus(string status) => Find($"Event.Status.{status}") ?? status;

    public static string Money(decimal amount) => Money(amount, includeCents: true);

    // Legacy USD prices keep their familiar symbol and follow the reader's number layout.
    public static string Money(decimal amount, bool includeCents) =>
        amount.ToString(includeCents ? "C" : "C0", DollarFormat(CurrentLanguage.Culture));

    public static string? Money(decimal? amount) => amount.HasValue ? Money(amount.Value) : null;

    public static string Money(decimal amount, string? currency, bool includeCents = true)
    {
        var code = Currencies.Stored(currency);
        if (code == Currencies.Legacy)
        {
            return Money(amount, includeCents);
        }

        var culture = CultureInfo.GetCultureInfo(CurrentLanguage.Culture);
        var digits = includeCents ? Currencies.Digits(code) : 0;
        return $"{amount.ToString($"N{digits}", culture)} {code}";
    }

    public static string? Money(decimal? amount, string? currency) =>
        amount.HasValue ? Money(amount.Value, currency) : null;

    public static string MoneyTotals(IReadOnlyList<CurrencyTotal> totals, string? emptyCurrency) =>
        totals.Count == 0 ? Money(0m, emptyCurrency) : string.Join(" · ", totals.Select(total => Money(total.Amount, total.Currency)));

    private static NumberFormatInfo DollarFormat(string culture) => _dollarFormats.GetOrAdd(culture, static name =>
    {
        var format = (NumberFormatInfo)CultureInfo.GetCultureInfo(name).NumberFormat.Clone();
        format.CurrencySymbol = "$";
        return NumberFormatInfo.ReadOnly(format);
    });

    /// <summary>Formats <c>{key}.{form}</c> for <paramref name="count"/>, passing the count as <c>{0}</c>.</summary>
    public static string Plural(string key, int count) => Plural(key, count, count);

    /// <summary>
    /// Formats the plural form of <paramref name="key"/> chosen by <paramref name="count"/> with
    /// <paramref name="arguments"/>. Languages fall back to <c>{key}.Other</c> for forms they do not define.
    /// </summary>
    public static string Plural(string key, long count, params object?[] arguments)
    {
        var form = CurrentLanguage.PluralForm(count);
        var format = Find($"{key}.{form}") ?? Get($"{key}.Other");
        return string.Format(CultureInfo.CurrentCulture, format, arguments);
    }
}

/// <summary>CLDR cardinal plural rules, returning the resource-key suffix for a count.</summary>
public static class PluralRules
{
    /// <summary>English and most Western European languages: 1 is "One", everything else "Other".</summary>
    public static string OneOther(long count) => count == 1 ? "One" : "Other";

    /// <summary>Ukrainian, Russian, and Belarusian: 1, 21, 31… "One"; 2–4, 22–24… "Few"; the rest "Many".</summary>
    public static string EastSlavic(long count)
    {
        var absolute = Math.Abs(count);
        var lastDigit = absolute % 10;
        var lastTwoDigits = absolute % 100;
        return lastTwoDigits is >= 11 and <= 14 ? "Many" : lastDigit switch
        {
            1 => "One",
            >= 2 and <= 4 => "Few",
            _ => "Many"
        };
    }
}
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenWish.Shared.Localization;
using Xunit;

namespace OpenWish.Shared.Tests.Localization;

// Guards that make adding a language a matter of translating Strings.resx and registering it in UiText.Languages.
public sealed partial class LocalizationResourceTests
{
    public static TheoryData<string> TranslatedLanguages()
    {
        var data = new TheoryData<string>();
        foreach (var language in UiText.Languages.Skip(1))
        {
            data.Add(language.Tag);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TranslatedLanguages))]
    public void TranslationDefinesEveryEnglishKey(string tag)
    {
        var english = Load("Strings.resx");
        var translated = Load($"Strings.{tag}.resx");

        Assert.Empty(english.Keys.Except(translated.Keys).Order());
        Assert.Empty(translated.Keys.Except(english.Keys).Order());
    }

    [Theory]
    [MemberData(nameof(TranslatedLanguages))]
    public void TranslationKeepsEveryPlaceholder(string tag)
    {
        var english = Load("Strings.resx");
        var translated = Load($"Strings.{tag}.resx");

        // Plural forms may omit the count, for example Ukrainian "One" wording without the number.
        var mismatches = english
            .Where(entry => translated.ContainsKey(entry.Key) && !IsPluralForm(entry.Key))
            .Where(entry => !Placeholders(entry.Value).SetEquals(Placeholders(translated[entry.Key])))
            .Select(entry => $"{entry.Key}: '{entry.Value}' -> '{translated[entry.Key]}'")
            .ToList();

        Assert.Empty(mismatches);
    }

    [Theory]
    [MemberData(nameof(TranslatedLanguages))]
    public void TranslationDefinesEveryPluralFormItsLanguageUses(string tag)
    {
        var language = UiText.Languages.Single(candidate => candidate.Tag == tag);
        var forms = Enumerable.Range(0, 200).Select(count => language.PluralForm(count)).ToHashSet();
        var translated = Load($"Strings.{tag}.resx");
        var families = Load("Strings.resx").Keys.Where(IsPluralForm).Select(key => key[..key.LastIndexOf('.')]).Distinct();

        var missing = families
            .SelectMany(family => forms.Select(form => $"{family}.{form}"))
            .Where(key => !translated.ContainsKey(key))
            .Order()
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void EveryPluralFamilyHasAnOtherFallback()
    {
        var english = Load("Strings.resx");
        var missing = english.Keys.Where(IsPluralForm)
            .Select(key => key[..key.LastIndexOf('.')])
            .Distinct()
            .Where(family => !english.ContainsKey($"{family}.Other"))
            .ToList();

        Assert.Empty(missing);
    }

    [Theory]
    [MemberData(nameof(TranslatedLanguages))]
    public void TranslatedLanguageHasAnInstallManifest(string tag)
    {
        var language = UiText.Languages.Single(candidate => candidate.Tag == tag);
        Assert.True(File.Exists(Path.Combine(SolutionDirectory(), "OpenWish.Web", "wwwroot", language.ManifestPath)), language.ManifestPath);
    }

    private static bool IsPluralForm(string key) => PluralSuffix().IsMatch(key);

    private static HashSet<string> Placeholders(string value) =>
        Placeholder().Matches(value).Select(match => match.Groups[1].Value).ToHashSet();

    private static Dictionary<string, string> Load(string fileName) =>
        XDocument.Load(Path.Combine(SolutionDirectory(), "OpenWish.Shared", "Localization", fileName))
            .Root!.Elements("data")
            .ToDictionary(element => (string)element.Attribute("name")!, element => (string?)element.Element("value") ?? string.Empty);

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenWish.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find OpenWish.slnx.");
    }

    [GeneratedRegex(@"\.(One|Few|Many|Other)$")]
    private static partial Regex PluralSuffix();

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();
}
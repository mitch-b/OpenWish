using System.Text.RegularExpressions;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Tests;

// Existing source assertions check both Razor structure and user-facing English copy.
// Resolve localization calls to that copy while leaving surrounding markup intact.
internal static partial class MarkupSource
{
    public static string Read(string path) => LocalizationCall().Replace(ReadWithCodeBehind(path), ExpandEnglish);

    // A component's code can live in partial-class files beside it (Name.razor.cs, Name.Feature.cs).
    private static string ReadWithCodeBehind(string path)
    {
        var source = File.ReadAllText(path);
        if (!path.EndsWith(".razor", StringComparison.Ordinal))
        {
            return source;
        }

        var directory = Path.GetDirectoryName(path)!;
        var component = Path.GetFileNameWithoutExtension(path);
        var codeBehind = Directory.EnumerateFiles(directory, $"{component}.*.cs")
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(File.ReadAllText);
        return string.Join("\n", [source, .. codeBehind]);
    }

    private static string ExpandEnglish(Match match)
    {
        var key = match.Groups["key"].Value;
        var english = UiText.FindEnglish(key) ?? throw new InvalidOperationException($"Missing English resource '{key}'.");
        var arguments = match.Groups["argument"].Captures;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index].Value.Trim();
            var expression = match.Groups["razor"].Success ? $"@{argument}" : $"{{{argument}}}";
            english = english.Replace($"{{{index}}}", expression, StringComparison.Ordinal);
        }

        return match.Groups["razor"].Success ? english : (arguments.Count == 0 ? "\"" : "$\"") + english + "\"";
    }

    // Arguments can contain expressions such as method calls and nested tuples.
    [GeneratedRegex("""(?<razor>@)?UiText\.Get\("(?<key>[\w.]+)"(?:,\s*(?<argument>(?:[^(),\r\n]|(?<depth>\()|(?<-depth>\))|(?(depth),|(?!)))+?)(?(depth)(?!)))*\)""")]
    private static partial Regex LocalizationCall();
}
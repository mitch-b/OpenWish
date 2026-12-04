# Localization

OpenWish ships English (`en`, the default) and Ukrainian (`uk`). The UI
language is the visitor's saved choice from the menu (an
`.AspNetCore.Culture` cookie). Without one, it is the first supported
language in the browser's `Accept-Language` list, and otherwise English.

## How text is looked up

All user-visible text lives in `src/OpenWish.Shared/Localization`:

- `Strings.resx` is the English source and fallback.
- `Strings.<tag>.resx` translates every key, keeping each `{n}` placeholder.
- `UiText.Get(key, args)` formats a string in the current UI culture.
- `UiText.Plural(key, count, args)` picks `key.One`, `key.Few`, `key.Many`,
  or `key.Other` with the language's plural rule. `count` is `{0}`.
- `UiText.Money(amount)` formats dollars with the culture's number layout.

Write whole sentences as one resource with placeholders. Do not build a
sentence from fragments or append English words, because word order and
grammar differ between languages.

## Adding a language

1. Add a `UiLanguage` entry to `UiText.Languages` with its tag, culture,
   native name, and a plural rule from `PluralRules` (add one if needed).
2. Copy `Strings.resx` to `Strings.<tag>.resx` and translate every value.
3. Copy `src/OpenWish.Web/wwwroot/manifest.webmanifest` to
   `manifest.<tag>.webmanifest` and translate its names and descriptions.
4. Add a `data-offline-language="<tag>"` section to
   `src/OpenWish.Web/wwwroot/offline.html`.
5. Run `dotnet test`. `LocalizationResourceTests` fails when a key,
   placeholder, plural form, or manifest is missing.

The language picker, browser negotiation, notifications, and identity
messages pick up the new language automatically.

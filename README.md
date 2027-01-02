**This repo is archived, please see [AurorisNet.Umbraco.Utils](https://github.com/auroris/AurorisNet.Umbraco.Utils).**

# URL Culture Fallback

URL Culture Fallback serves missing translations through the fallback languages configured in Umbraco. It applies the same language chain to URLs, navigation and property values. A page must be published in a language in that chain.

## Install

Add the package to your Umbraco web project and restart the site. Umbraco discovers its composer automatically.

```xml
<PackageReference Include="AurorisNet.Umbraco.CultureFallback" Version="18.*" />
```

In **Settings → Languages**, choose a fallback language for the language that needs one. Assign the languages to the site's domains or culture-specific paths in Umbraco. For example, with French falling back to English, an English-only page named **Guide** appears at `/guide/` on the French domain. A translated sibling keeps its own segment if the two would share a URL. The fallback page receives a language suffix such as `-en`.

Property reads use Umbraco's language fallback by default. An explicit fallback policy on a property read takes precedence.

Existing Razor menus can use `@child.Name`. On the French site, a translated page shows its French name and an English-only **Guide** shows **Guide**. The same lookup applies to strongly typed page models.

## Mark the language of fallback text

A French address can show an English page, and one empty French property can show its English value. Say so in the HTML: a screen reader otherwise reads the English text with a French voice ([WCAG 3.1.2](https://www.w3.org/WAI/WCAG22/Understanding/language-of-parts)), and a reader gets no explanation. Inject `LanguageFallbacks` into the view and ask it which language the text is in.

```razor
@inherits Umbraco.Cms.Web.Common.Views.UmbracoViewPage
@inject AurorisNet.Umbraco.CultureFallback.LanguageFallbacks Fallbacks
@{
    var served = Fallbacks.PageLanguage(Model);
    var title = Fallbacks.ValueLanguage(Model, "title");
    var untranslated = served.IsFallback && served.Requested!.StartsWith("fr") && !served.Culture!.StartsWith("fr");
}
@if (untranslated)
{
    <p class="notice">Cette page n’est pas encore offerte en français.</p>
}
<article lang="@served.Lang">
    <h1 lang="@title.Lang">@Model.Value("title")</h1>
</article>
```

Keep the site's own language on `<html lang>` and put the fallback language on the parts that need it, the `<title>` element included. `Lang` is null for text in the requested language, and Razor then leaves the attribute out.

| Call | Answers for |
|---|---|
| `PageLanguage(page, culture)` | The page as a whole and its `Name`, which also suits links in menus and breadcrumbs. |
| `ValueLanguage(content, alias, culture)` | One property of a page or a block, as `Value(alias)` reads it. |

Without `culture`, both use the request's. The answer has these members:

| Member | Value |
|---|---|
| `Requested` | The culture asked for. |
| `Culture` | The culture the text comes from. It is null when no language in the chain has the text. |
| `IsFallback` | True when the text comes from another language than the one asked for. |
| `Lang` | `Culture` when `IsFallback` is true, otherwise null. |

- The whole chain counts. With Canadian French falling back to French and French to English, a page that has no Canadian French answers `fr`, or `en` when it has no French either.
- Only published languages count on a published page. In a preview, a language counts as soon as the page has a name in it.
- Text that does not vary by culture has no recorded language, so it counts as being in the requested one. `IsFallback` is false for it.

These calls only read. Addresses, menus and values stay as they are.

## Supported Umbraco releases

- Umbraco 18: <!-- umbraco-releases 18 -->18.3.2 to 18.4.0<!-- /umbraco-releases --> (.NET 10)

The package also installs on later Umbraco releases, which have not been tested with it.

See the [developer guide](https://github.com/auroris/AurorisNet.Umbraco.CultureFallback/blob/main/docs/developing.md) for local package testing and releases.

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

## Supported Umbraco releases

- Umbraco 18: <!-- umbraco-releases 18 -->18.3.2 to 18.4.0<!-- /umbraco-releases --> (.NET 10)

The package also installs on later Umbraco releases, which have not been tested with it.

See the [developer guide](https://github.com/auroris/AurorisNet.Umbraco.CultureFallback/blob/main/docs/developing.md) for local package testing and manual releases.

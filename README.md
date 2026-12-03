# Culture Fallback

An Umbraco composer uses the configured language fallback chain for published pages, navigation and property values. A translated sibling keeps its URL when another language supplies a fallback page with the same segment. Unpublished content remains unavailable.

## Supported Umbraco releases

- Umbraco 18: <!-- umbraco-releases 18 -->18.3.2<!-- /umbraco-releases --> (.NET 10)

Reference the package and configure the fallback language in Umbraco. The composer registers the URL provider, content finder and published-content services during startup.

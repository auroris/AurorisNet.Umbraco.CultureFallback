using File = System.IO.File;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.ContentEditing;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.PublishedCache;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Web;
using Umbraco.Extensions;

namespace AurorisNet.Umbraco.CultureFallback.Tests;

/// <summary>
/// A view learns which language a page and each value came from. Canadian French falls back to French, French to English,
/// and German to nothing. The view is the one the README shows, with a menu added.
/// </summary>
[Collection("Umbraco hosts")]
public sealed class ServedLanguageHttpTests
{
    private const string Notice = "<p class=\"notice\">Cette page n’est pas encore offerte en français.</p>";

    [Fact]
    public async Task A_view_marks_the_page_the_value_and_the_link_that_come_from_another_language()
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var host = await TestSite.StartAsync("", true, "Nothing", cancel);
        using var scope = host.CreateScope();
        var services = scope.ServiceProvider;
        var contents = services.GetRequiredService<IContentService>();
        var types = services.GetRequiredService<IContentTypeService>();
        var languages = services.GetRequiredService<ILanguageService>();
        foreach (var language in new[]
        {
            new Language("fr", "French") { FallbackIsoCode = "en" },
            new Language("fr-CA", "Canadian French") { FallbackIsoCode = "fr" },
            new Language("de", "German"),
        })
            Assert.True((await languages.CreateAsync(language, Constants.Security.SuperUserKey)).Success);

        var strings = services.GetRequiredService<global::Umbraco.Cms.Core.Strings.IShortStringHelper>();
        var template = new Template(strings, "Language test", "LanguageTest")
        {
            Content = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Views", "LanguageTest.cshtml"), cancel),
        };
        Assert.True((await services.GetRequiredService<ITemplateService>().CreateAsync(template, Constants.Security.SuperUserKey)).Success);
        var text = await services.GetRequiredService<IDataTypeService>().GetAsync(Constants.DataTypes.Guids.TextstringGuid);
        ContentType PageType(string alias, ContentVariation variation)
        {
            var type = new ContentType(strings, Constants.System.Root)
            {
                Alias = alias, Name = alias, AllowedAsRoot = true, Variations = variation, AllowedTemplates = [template],
            };
            type.SetDefaultTemplate(template);
            type.AddPropertyType(new PropertyType(strings, text!) { Name = "Title", Alias = "title", Variations = variation });
            type.AddPropertyType(new PropertyType(strings, text!) { Name = "Code", Alias = "code", Variations = ContentVariation.Nothing });
            return type;
        }
        Assert.True((await types.CreateAsync(PageType("translatedPage", ContentVariation.Culture), Constants.Security.SuperUserKey)).Success);
        Assert.True((await types.CreateAsync(PageType("plainPage", ContentVariation.Nothing), Constants.Security.SuperUserKey)).Success);

#pragma warning disable CS0618
        IContent Create(int parent, params (string Culture, string Name, string? Title)[] texts)
        {
            var page = contents.Create(texts[0].Name, parent, "translatedPage");
            foreach (var (culture, name, title) in texts)
            {
                page.SetCultureName(name, culture);
                page.SetValue("title", title, culture);
            }
            page.SetValue("code", "4W-1");
            Assert.True(contents.Save(page).Success);
            Assert.True(contents.Publish(page, [.. texts.Select(item => item.Culture)]).Success);
            return page;
        }
        var home = Create(Constants.System.Root, ("en", "Home", "Home in English"), ("fr", "Accueil", "Accueil traduit"),
            ("fr-CA", "Accueil canadien", "Accueil canadien"));
        var domains = await services.GetRequiredService<IDomainService>().UpdateDomainsAsync(home.Key, new DomainsUpdateModel
        {
            DefaultIsoCode = "en",
            Domains = [new() { DomainName = "en.language.test", IsoCode = "en" }, new() { DomainName = "fr.language.test", IsoCode = "fr" },
                new() { DomainName = "ca.language.test", IsoCode = "fr-CA" }],
        });
        Assert.True(domains.Success);
        var guide = Create(home.Id, ("en", "Guide", "English guide"));
        var untitled = Create(home.Id, ("en", "Orders", "Orders in English"), ("fr", "Commandes", null));
        var french = Create(home.Id, ("fr", "Nouvelles", "Nouvelles en français"));
        var withdrawn = Create(home.Id, ("en", "Notice", "English notice"), ("fr", "Avis", "Avis retiré"));
        Assert.True(contents.Unpublish(withdrawn, "fr").Success);
        var plain = contents.Create("Plain", Constants.System.Root, "plainPage");
        plain.SetValue("title", "One text for all");
        Assert.True(contents.Save(plain).Success);
        Assert.True(contents.Publish(plain, ["*"]).Success);
#pragma warning restore CS0618

        // What a visitor receives.
        var translatedHome = await Page("fr.language.test", "/");
        Assert.Contains("<article><h1>Accueil traduit</h1></article>", translatedHome);
        Assert.DoesNotContain("notice", translatedHome);
        Assert.Contains("<a lang=\"en\">Guide</a>", translatedHome);
        Assert.Contains("<a>Commandes</a>", translatedHome);
        Assert.Contains("<a lang=\"en\">Notice</a>", translatedHome);
        var englishGuide = await Page("fr.language.test", "/guide/");
        Assert.Contains(Notice, englishGuide);
        Assert.Contains("<article lang=\"en\"><h1 lang=\"en\">English guide</h1></article>", englishGuide);
        var missingTitle = await Page("fr.language.test", "/commandes/");
        Assert.DoesNotContain("notice", missingTitle);
        Assert.Contains("<article><h1 lang=\"en\">Orders in English</h1></article>", missingTitle);
        Assert.Contains("<article><h1>Accueil canadien</h1></article>", await Page("ca.language.test", "/"));
        var news = await Page("ca.language.test", "/nouvelles/");
        Assert.Contains("<article lang=\"fr\"><h1 lang=\"fr\">Nouvelles en français</h1></article>", news);
        Assert.DoesNotContain("notice", news);
        Assert.Contains("<article lang=\"fr\"><h1 lang=\"en\">Orders in English</h1></article>", await Page("ca.language.test", "/commandes/"));
        Assert.Contains("<article lang=\"en\"><h1 lang=\"en\">English guide</h1></article>", await Page("ca.language.test", "/guide/"));
        Assert.Contains("<article><h1>English guide</h1></article>", await Page("en.language.test", "/guide/"));

        // The same answers for a culture that the caller names.
        using var context = services.GetRequiredService<IUmbracoContextFactory>().EnsureUmbracoContext();
        var cache = services.GetRequiredService<IPublishedContentCache>();
        var fallbacks = services.GetRequiredService<LanguageFallbacks>();
        IPublishedContent Published(IContent page) => cache.GetById(false, page.Key)!;
        Assert.Equal(new ServedLanguage("fr-CA", "fr"), fallbacks.PageLanguage(Published(french), "fr-CA"));
        Assert.Equal(new ServedLanguage("fr-CA", "en"), fallbacks.PageLanguage(Published(guide), "fr-CA"));
        Assert.Equal(new ServedLanguage("fr", "fr"), fallbacks.PageLanguage(Published(untitled), "fr"));
        Assert.Equal(new ServedLanguage("fr-CA", "en"), fallbacks.ValueLanguage(Published(untitled), "title", "fr-CA"));
        foreach (var culture in new[] { "en", "fr", "fr-CA", "de" })
            foreach (var page in new[] { home, guide, untitled, french, withdrawn })
            {
                // The answer names the language in which Umbraco finds the same value without a fallback.
                var value = Published(page).Value<string>("title", culture) ?? "";
                var language = fallbacks.ValueLanguage(Published(page), "title", culture).Culture;
                Assert.Equal(value, language is null ? "" : Published(page).Value<string>("title", language, fallback: Fallback.To(Fallback.None)));
            }

        // French was published and taken back. Its draft, which a preview shows, is still in French.
        Assert.Equal("en", fallbacks.PageLanguage(Published(withdrawn), "fr").Lang);
        Assert.Equal("en", fallbacks.ValueLanguage(Published(withdrawn), "title", "fr").Lang);
        var draft = cache.GetById(true, withdrawn.Key)!;
        Assert.Equal(new ServedLanguage("fr", "fr"), fallbacks.PageLanguage(draft, "fr"));
        Assert.Equal(new ServedLanguage("fr", "fr"), fallbacks.ValueLanguage(draft, "title", "fr"));
        Assert.Equal("en", fallbacks.PageLanguage(cache.GetById(true, guide.Key)!, "fr").Lang);

        // Nothing in English, and nothing in a language that has no fallback.
        foreach (var culture in new[] { "en", "de" })
        {
            Assert.Equal(new ServedLanguage(culture, null), fallbacks.PageLanguage(Published(french), culture));
            Assert.False(fallbacks.PageLanguage(Published(french), culture).IsFallback);
            Assert.Null(fallbacks.ValueLanguage(Published(french), "title", culture).Culture);
        }

        // Text that is the same in every language, and a property that does not exist.
        Assert.Equal(new ServedLanguage("fr", "fr"), fallbacks.PageLanguage(Published(plain), "fr"));
        Assert.Equal(new ServedLanguage("fr", "fr"), fallbacks.ValueLanguage(Published(plain), "title", "fr"));
        Assert.Equal(new ServedLanguage("fr", "fr"), fallbacks.ValueLanguage(Published(guide), "code", "fr"));
        Assert.Equal(new ServedLanguage("fr", null), fallbacks.ValueLanguage(Published(guide), "absent", "fr"));

        async Task<string> Page(string site, string path)
        {
            using var client = new HttpClient { BaseAddress = host.Address };
            client.DefaultRequestHeaders.Host = site;
            return System.Net.WebUtility.HtmlDecode(await client.GetStringAsync(path, cancel));
        }
    }
}

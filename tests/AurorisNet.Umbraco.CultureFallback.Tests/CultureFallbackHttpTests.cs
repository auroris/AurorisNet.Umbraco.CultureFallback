using System.Net;
using File = System.IO.File;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.ContentEditing;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Cms.Core.Web;
using Umbraco.Extensions;

namespace AurorisNet.Umbraco.CultureFallback.Tests;

/// <summary>
/// French falls back to English in the saved export. Under a French domain, a translated page keeps its French URL and
/// content, an English-only page is served under its English segment with its English content, and an English-only
/// sibling whose segment a translation holds takes the <c>-en</c> suffix. Drafts stay unpublished.
/// </summary>
[Collection("Umbraco hosts")]
public sealed class CultureFallbackHttpTests
{
    private const string English = "en.fallback.test";
    private const string French = "fr.fallback.test";
    private const string FrenchAlias = "fr2.fallback.test";

    // The page type either has the model class below, or none and Umbraco builds one while the site runs (InMemoryAuto).
    [Theory]
    [InlineData("", true, "fallbackPage", "Nothing")]
    [InlineData("/portal", true, "plainPage", "InMemoryAuto")]
    [InlineData("/portal", false, "fallbackPage", "Nothing")]
    public async Task A_French_URL_serves_the_French_page_or_the_English_one_where_the_translation_is_missing(
        string prefix, bool addTrailingSlash, string pageAlias, string modelsMode)
    {
        await using var host = await TestSite.StartAsync(prefix, addTrailingSlash, modelsMode, TestContext.Current.CancellationToken);
        using var scope = host.CreateScope();
        var services = scope.ServiceProvider;
        var types = services.GetRequiredService<IContentTypeService>();
        var contents = services.GetRequiredService<IContentService>();

        var languages = services.GetRequiredService<ILanguageService>();
        var frenchLanguage = new Language("fr", "French") { FallbackIsoCode = "en" };
        Assert.True((await languages.CreateAsync(frenchLanguage, Constants.Security.SuperUserKey)).Success);
        Assert.True((await languages.CreateAsync(new Language("fr-CA", "Canadian French") { FallbackIsoCode = "fr" }, Constants.Security.SuperUserKey)).Success);
        var strings = services.GetRequiredService<global::Umbraco.Cms.Core.Strings.IShortStringHelper>();
        var template = new Template(strings, "Fallback test", "FallbackTest")
        {
            Content = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Views", "FallbackTest.cshtml"), TestContext.Current.CancellationToken)
        };
        Assert.True((await services.GetRequiredService<ITemplateService>().CreateAsync(template, Constants.Security.SuperUserKey)).Success);
        var text = await services.GetRequiredService<IDataTypeService>().GetAsync(Constants.DataTypes.Guids.TextstringGuid);
        var pageType = new ContentType(strings, Constants.System.Root)
        {
            Alias = pageAlias, Name = "Fallback page", AllowedAsRoot = true, Variations = ContentVariation.Culture,
            AllowedTemplates = [template],
        };
        pageType.SetDefaultTemplate(template);
        pageType.AddPropertyType(new PropertyType(strings, text!) { Name = "Title", Alias = "title", Variations = ContentVariation.Culture });
        Assert.True((await types.CreateAsync(pageType, Constants.Security.SuperUserKey)).Success);

#pragma warning disable CS0618
        IContent Create(int parent, string? english, string? french, string title, string? frenchTitle = null, bool publish = true)
        {
            var page = contents.Create(english ?? french!, parent, pageAlias);
            page.TemplateId = pageType.DefaultTemplate?.Id;
            if (english is not null) { page.SetCultureName(english, "en"); page.SetValue("title", title, "en"); }
            if (french is not null) { page.SetCultureName(french, "fr"); page.SetValue("title", frenchTitle ?? title, "fr"); }
            Assert.True(contents.Save(page).Success);
            if (publish)
            {
                var result = contents.Publish(page, english is not null && french is not null ? ["*"] : [english is not null ? "en" : "fr"]);
                Assert.True(result.Success, string.Join(" ", result.EventMessages?.GetAll().Select(message => message.Message) ?? []));
            }
            return page;
        }
        var site = Create(Constants.System.Root, "Fallback website", "Site de repli", "Fallback home", "Accueil de repli");
        var domains = await services.GetRequiredService<IDomainService>().UpdateDomainsAsync(site.Key, new DomainsUpdateModel
        {
            DefaultIsoCode = "en",
            Domains = [new DomainModel { DomainName = English, IsoCode = "en" }, new DomainModel { DomainName = French, IsoCode = "fr" },
                new DomainModel { DomainName = FrenchAlias, IsoCode = "fr" }, new DomainModel { DomainName = French + "/fr", IsoCode = "fr" }],
        });
        Assert.True(domains.Success);
        var orders = Create(site.Id, "Orders", "Commandes", "Orders in English", "Commandes traduites");
        var guide = Create(site.Id, "Guide", null, "English guide");
        Create(guide.Id, "Chapter", null, "English chapter");
        var englishCommandes = Create(site.Id, "Commandes", null, "English page named commandes");
        Create(site.Id, "Draft", "Brouillon", "Draft page", publish: false);
        var otherSite = Create(Constants.System.Root, "Other site", null, "Other home");
        var otherDomains = await services.GetRequiredService<IDomainService>().UpdateDomainsAsync(otherSite.Key, new DomainsUpdateModel
        {
            DefaultIsoCode = "en", Domains = [new DomainModel { DomainName = "other.fallback.test", IsoCode = "en" }],
        });
        Assert.True(otherDomains.Success);
        var otherGuide = Create(otherSite.Id, "Other guide", null, "Other guide");
#pragma warning restore CS0618

        Assert.True(orders.TemplateId > 0, $"Template ID {orders.TemplateId}");
        var urls = services.GetRequiredService<IDocumentUrlService>();
        Assert.Equal("orders", urls.GetUrlSegment(orders.Key, "en", false));
        Assert.Equal("commandes", urls.GetUrlSegment(orders.Key, "fr", false));
        var fallback = services.GetRequiredService<CultureFallback>();
        Assert.NotNull(fallback.Route(orders.Key, "fr", new Uri("http://" + French)));
        using var english = Client(host.Address, English);
        Assert.Contains("Orders in English", await Page(english, prefix + "/orders/"));
        Assert.Contains("English page named commandes", await Page(english, prefix + "/commandes/"));

        using var french = Client(host.Address, French);
        var translated = await Page(french, prefix + "/commandes/");
        Assert.Contains("Commandes traduites", translated);
        Assert.DoesNotContain("Orders in English", translated);
        Assert.Contains("English guide", await Page(french, prefix + "/guide/"));
        Assert.Contains("English chapter", await Page(french, prefix + "/guide/chapter/"));
        Assert.Contains("English page named commandes", await Page(french, prefix + "/commandes-en/"));
        Assert.Equal(HttpStatusCode.NotFound, (await french.GetAsync(prefix + "/brouillon/", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await french.GetAsync(prefix + "/orders/", TestContext.Current.CancellationToken)).StatusCode);

        var slash = addTrailingSlash ? "/" : "";
        var pathHome = await Page(french, prefix + "/fr/");
        Assert.Contains($"<a href=\"{prefix}/fr/guide{slash}\">Guide</a>", pathHome);
        Assert.Contains("English guide", await Page(french, $"{prefix}/fr/guide{slash}"));
        foreach (var hostname in new[] { French, FrenchAlias })
        {
            using var client = Client(host.Address, hostname);
            var home = await Page(client, prefix + "/");
            Assert.Contains("Accueil de repli", home);
            Assert.Contains($"<a href=\"{prefix}/commandes{slash}\">Commandes</a>", home);
            Assert.Contains($"<a href=\"{prefix}/guide{slash}\">Guide</a>", home);
            Assert.Contains($"<a href=\"{prefix}/commandes-en{slash}\">Commandes</a>", home);
            Assert.DoesNotContain("/brouillon", home);
        }

        using var context = services.GetRequiredService<IUmbracoContextFactory>().EnsureUmbracoContext();
        var publishedUrls = services.GetRequiredService<IPublishedUrlProvider>();
        var englishAddress = new Uri("http://" + English);
        var aliasAddress = new Uri("http://" + FrenchAlias);
        Assert.Equal($"{prefix}/commandes{slash}", publishedUrls.GetUrl(orders.Key, UrlMode.Relative, "fr", englishAddress));
        Assert.Equal($"{prefix}/guide{slash}", publishedUrls.GetUrl(guide.Key, UrlMode.Relative, "fr", englishAddress));
        Assert.Equal($"http://{FrenchAlias}{prefix}/guide{slash}", publishedUrls.GetUrl(guide.Key, UrlMode.Absolute, "fr", aliasAddress));

        var filter = services.GetRequiredService<IPublishedContentStatusFilteringService>();
        Assert.False(fallback.IsAvailable(otherGuide.Key, "fr"));
        Assert.Equal([guide.Key, orders.Key], filter.FilterAvailable([guide.Key, otherGuide.Key, orders.Key], "fr").Select(page => page.Key));
        Assert.Contains(otherGuide.Key, filter.FilterAvailable([otherGuide.Key], "en").Select(page => page.Key));

        var pages = filter.FilterAvailable([orders.Key, guide.Key], "fr").ToArray();
        Assert.Equal([orders.Key, guide.Key], pages.Select(page => page.Key));
        if (pageAlias == "fallbackPage") Assert.All(pages, page => Assert.IsType<FallbackTestPage>(page));
        var rebuilds = modelsMode == "InMemoryAuto";
        Assert.Equal(rebuilds, services.GetRequiredService<IPublishedModelFactory>() is IAutoPublishedModelFactory);
        if (rebuilds) Assert.All(pages, page => Assert.IsAssignableFrom<PublishedContentModel>(page));
        var variations = services.GetRequiredService<IVariationContextAccessor>();
        var original = variations.VariationContext;
        try
        {
            // Read the same models in several cultures, including two hops to the English-only guide.
            variations.VariationContext = new VariationContext("fr-CA");
            Assert.Equal("Commandes", pages[0].Name);
            Assert.Equal("Guide", pages[1].Name);
            Assert.False(pages[1].Cultures.ContainsKey("fr-CA"));
            variations.VariationContext = new VariationContext("en");
            Assert.Equal("Orders", pages[0].Name);
            variations.VariationContext = new VariationContext("de");
            Assert.Equal(string.Empty, pages[1].Name);
        }
        finally
        {
            variations.VariationContext = original;
        }

        // A read in a culture with a fallback language takes the fallback's value, unless the read names its own policy.
        Assert.Equal("English guide", pages[1].Value<string>("title", culture: "fr"));
        Assert.Equal("English guide", pages[1].Value<string>("title", culture: "fr-CA"));
        Assert.Equal("Commandes traduites", pages[0].Value<string>("title", culture: "fr-CA"));
        Assert.Equal("none", pages[1].Value<string>("title", culture: "fr", fallback: Fallback.ToDefaultValue, defaultValue: "none"));

        // A language switcher on the English site links to the French site, and one on the French site stays relative.
        Assert.Matches($@"^http://fr2?\.fallback\.test{prefix}/guide{slash}$", publishedUrls.GetUrl(guide.Key, UrlMode.Auto, "fr", englishAddress));
        Assert.Equal($"{prefix}/guide{slash}", publishedUrls.GetUrl(guide.Key, UrlMode.Auto, "fr", new Uri("http://" + French)));

        // The guide gets a French translation named after the suffixed URL of the English-only page. The translation owns
        // that URL from the next request on, also on the connection that asked before, and the English-only page moves.
        Assert.Equal("commandes-en", fallback.Segment(englishCommandes.Key, "fr"));
#pragma warning disable CS0618
        var translatedGuide = contents.GetById(guide.Key)!;
        translatedGuide.SetCultureName("Commandes EN", "fr");
        translatedGuide.SetValue("title", "Guide traduit", "fr");
        Assert.True(contents.Save(translatedGuide).Success);
        Assert.True(contents.Publish(translatedGuide, ["fr"]).Success);
#pragma warning restore CS0618
        Assert.Equal("commandes-en", urls.GetUrlSegment(guide.Key, "fr", false));
        Assert.Equal("commandes-en-2", fallback.Segment(englishCommandes.Key, "fr"));
        Assert.Equal($"{prefix}/commandes-en-2{slash}", publishedUrls.GetUrl(englishCommandes.Key, UrlMode.Relative, "fr", englishAddress));
        Assert.Contains("Guide traduit", await Page(french, prefix + "/commandes-en/"));
        Assert.Contains("English page named commandes", await Page(french, prefix + "/commandes-en-2/"));
        Assert.Contains("English chapter", await Page(french, prefix + "/commandes-en/chapter/"));
        Assert.Equal(HttpStatusCode.NotFound, (await french.GetAsync(prefix + "/guide/", TestContext.Current.CancellationToken)).StatusCode);
        var changedHome = await Page(french, prefix + "/");
        Assert.Contains($"<a href=\"{prefix}/commandes-en{slash}\">Commandes EN</a>", changedHome);
        Assert.Contains($"<a href=\"{prefix}/commandes-en-2{slash}\">Commandes</a>", changedHome);

        // French loses its fallback language: the next request serves French pages only, and Canadian French stops there.
        frenchLanguage.FallbackIsoCode = null;
        Assert.True((await languages.UpdateAsync(frenchLanguage, Constants.Security.SuperUserKey)).Success);
        Assert.Empty(fallback.Chain("fr"));
        Assert.Equal(["fr-CA", "fr"], fallback.Chain("fr-CA").ToArray());
        Assert.Contains("Commandes traduites", await Page(french, prefix + "/commandes/"));
        Assert.Equal(HttpStatusCode.NotFound, (await french.GetAsync(prefix + "/commandes-en-2/", TestContext.Current.CancellationToken)).StatusCode);
    }

    private static HttpClient Client(Uri address, string host)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = address };
        client.DefaultRequestHeaders.Host = host;
        return client;
    }

    private static async Task<string> Page(HttpClient client, string path)
    {
        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {client.DefaultRequestHeaders.Host}{path} returned {response.StatusCode}: {html}");
        return html;
    }
}

[PublishedModel("fallbackPage")]
public sealed class FallbackTestPage(IPublishedContent content, IPublishedValueFallback fallback) : PublishedContentModel(content, fallback);

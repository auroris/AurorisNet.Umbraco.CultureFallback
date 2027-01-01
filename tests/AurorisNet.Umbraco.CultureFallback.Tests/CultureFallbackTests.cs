using System.Collections;
using System.Reflection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.Umbraco.CultureFallback.Tests;

public sealed class CultureFallbackTests
{
    [Fact]
    public void The_container_releases_the_sites_scoped_provider_after_decoration()
    {
        var services = new ServiceCollection();
        services.AddScoped<ITestProvider>(_ => new SiteProvider());
        CultureFallbackExtensions.Decorate<ITestProvider>(services, (site, _) => new Decorator(site));
        using var root = services.BuildServiceProvider(validateScopes: true);
        SiteProvider native;
        using (var scope = root.CreateScope())
        {
            var service = Assert.IsType<Decorator>(scope.ServiceProvider.GetRequiredService<ITestProvider>());
            native = Assert.IsType<SiteProvider>(service.Native);
            Assert.Same(service, scope.ServiceProvider.GetRequiredService<ITestProvider>());
            Assert.False(native.Disposed);
        }
        Assert.True(native.Disposed);
    }

    [Theory]
    [InlineData(ServiceLifetime.Singleton)]
    [InlineData(ServiceLifetime.Scoped)]
    [InlineData(ServiceLifetime.Transient)]
    public void A_service_registered_by_type_is_decorated_and_keeps_its_lifetime(ServiceLifetime lifetime)
    {
        IServiceCollection services = new ServiceCollection();
        services.Add(ServiceDescriptor.Describe(typeof(ITestProvider), typeof(SiteProvider), lifetime));
        CultureFallbackExtensions.Decorate<ITestProvider>(services, (site, _) => new Decorator(site));
        using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        using var otherScope = root.CreateScope();

        var first = Assert.IsType<Decorator>(scope.ServiceProvider.GetRequiredService<ITestProvider>());
        var second = Assert.IsType<Decorator>(scope.ServiceProvider.GetRequiredService<ITestProvider>());
        var elsewhere = Assert.IsType<Decorator>(otherScope.ServiceProvider.GetRequiredService<ITestProvider>());

        Assert.IsType<SiteProvider>(first.Native);
        Assert.Equal(lifetime != ServiceLifetime.Transient, ReferenceEquals(first, second));
        Assert.Equal(lifetime != ServiceLifetime.Transient, ReferenceEquals(first.Native, second.Native));
        Assert.Equal(lifetime == ServiceLifetime.Singleton, ReferenceEquals(first, elsewhere));
        Assert.Equal(lifetime == ServiceLifetime.Singleton, ReferenceEquals(first.Native, elsewhere.Native));
    }

    [Fact]
    public void Only_the_last_registration_is_decorated_and_an_earlier_or_keyed_one_stays_as_it_is()
    {
        var first = new SiteProvider();
        var last = new SiteProvider();
        var keyed = new SiteProvider();
        var services = new ServiceCollection();
        services.AddSingleton<ITestProvider>(first);
        services.AddSingleton<ITestProvider>(last);
        services.AddKeyedSingleton<ITestProvider>("keyed", keyed);
        CultureFallbackExtensions.Decorate<ITestProvider>(services, (site, _) => new Decorator(site));
        using var root = services.BuildServiceProvider(validateScopes: true);

        var all = root.GetServices<ITestProvider>().ToArray();

        Assert.Equal(2, all.Length);
        Assert.Same(first, all[0]);
        Assert.Same(last, Assert.IsType<Decorator>(all[1]).Native);
        Assert.Same(all[1], root.GetRequiredService<ITestProvider>());
        Assert.Same(keyed, root.GetRequiredKeyedService<ITestProvider>("keyed"));
    }

    private interface ITestProvider { }
    private sealed record Decorator(ITestProvider Native) : ITestProvider;
    private sealed class SiteProvider : ITestProvider, IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void A_culture_other_than_the_default_with_a_fallback_language_takes_the_fallback()
    {
        var chains = LanguageFallbacks.Chains([("en", true, null), ("fr", false, "en"), ("es", false, "en"), ("de", false, null)]);
        Assert.Equal(["fr", "en"], chains["fr"]);
        Assert.Equal(["es", "en"], chains["ES"]);
        Assert.False(chains.ContainsKey("en"));
        Assert.False(chains.ContainsKey("de"));
    }

    [Fact]
    public void A_chain_follows_each_fallback_and_stops_at_a_loop_or_an_unknown_language()
    {
        var chains = LanguageFallbacks.Chains([("en", true, "fr"), ("fr", false, "en"), ("pt", false, "es"), ("es", false, "fr"),
            ("it", false, "removed"), ("a", false, "b"), ("b", false, "a")]);
        Assert.Equal(["pt", "es", "fr", "en"], chains["pt"]);
        Assert.Equal(["fr", "en"], chains["fr"]);
        Assert.Equal(["a", "b"], chains["a"]);
        Assert.False(chains.ContainsKey("en"));
        Assert.False(chains.ContainsKey("it"));
    }

    [Fact]
    public void A_translated_page_keeps_its_segment_and_a_colliding_fallback_page_takes_the_language_suffix()
    {
        var translated = Guid.NewGuid();
        var fallback = Guid.NewGuid();
        var sibling = Guid.NewGuid();
        var paths = CultureFallback.AllocateSegments([(fallback, "orders", "en"), (sibling, "orders-en", "en"), (translated, "orders", null)]);
        Assert.Equal("orders", paths[translated]);
        Assert.Equal("orders-en", paths[sibling]);
        Assert.Equal("orders-en-2", paths[fallback]);
    }

    [Fact]
    public void Fallback_pages_without_a_collision_keep_their_segments_and_the_suffix_names_the_language_served()
    {
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var guide = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var paths = CultureFallback.AllocateSegments([(second, "news", "fr"), (first, "news", "en"), (guide, "guide", "en"), (missing, null, "en")]);
        Assert.Equal("news", paths[first]);
        Assert.Equal("news-fr", paths[second]);
        Assert.Equal("guide", paths[guide]);
        Assert.False(paths.ContainsKey(missing));
    }

    [Fact]
    public void A_failed_read_of_the_languages_is_tried_again_and_a_good_one_is_kept_until_a_language_changes()
    {
        ILanguage[] saved = [new Language("en", "English") { IsDefault = true }, new Language("fr", "French") { FallbackIsoCode = "en" }];
        var reads = 0;
        var fallbacks = new LanguageFallbacks(Languages(() =>
        {
            reads++;
            return reads == 1 ? throw new InvalidOperationException("The database is not ready.") : saved;
        }), new Variations());

        Assert.Throws<InvalidOperationException>(() => fallbacks.Chain("fr"));
        Assert.Equal(["fr", "en"], fallbacks.Chain("fr").ToArray());
        Assert.True(fallbacks.Applies("FR"));
        Assert.False(fallbacks.Applies("en"));
        Assert.Equal(2, reads);

        // A saved language reaches the chains only when Umbraco announces the change.
        saved = [new Language("en", "English") { IsDefault = true }, new Language("fr", "French")];
        Assert.Equal(["fr", "en"], fallbacks.Chain("fr").ToArray());
        new LanguageFallbacksRefresh(fallbacks).Handle(null!);
        Assert.Empty(fallbacks.Chain("fr"));
        Assert.Equal(3, reads);
    }

    [Fact]
    public void Without_a_culture_the_chain_is_the_current_requests_and_no_culture_at_all_reads_no_languages()
    {
        var reads = 0;
        var variations = new Variations();
        var fallbacks = new LanguageFallbacks(Languages(() =>
        {
            reads++;
            return [new Language("en", "English") { IsDefault = true }, new Language("fr", "French") { FallbackIsoCode = "en" }];
        }), variations);

        Assert.Empty(fallbacks.Chain());
        Assert.False(fallbacks.Applies(""));
        Assert.Equal(0, reads);

        variations.VariationContext = new VariationContext("fr");
        Assert.Equal(["fr", "en"], fallbacks.Chain().ToArray());
        Assert.Empty(fallbacks.Chain("en"));
    }

    [Theory]
    [InlineData("fr", "fr", false, null)]
    [InlineData("fr-CA", "FR-ca", false, null)]
    [InlineData("fr-CA", "fr", true, "fr")]
    [InlineData("fr", "en", true, "en")]
    [InlineData("fr", null, false, null)]
    [InlineData(null, null, false, null)]
    public void Only_text_from_another_language_gets_a_lang_attribute(string? requested, string? culture, bool isFallback, string? lang)
    {
        var served = new ServedLanguage(requested, culture);
        Assert.Equal(isFallback, served.IsFallback);
        Assert.Equal(lang, served.Lang);
    }

    [Fact]
    public void A_model_factory_that_rebuilds_its_models_is_still_one_after_decoration()
    {
        var site = new RebuildingFactory();
        var decorated = Assert.IsAssignableFrom<IAutoPublishedModelFactory>(Decorated(site));

        // Umbraco locks on, asks and resets the registered factory when a content type changes.
        Assert.Same(site.SyncRoot, decorated.SyncRoot);
        Assert.True(decorated.Enabled);
        decorated.Reset();
        Assert.Equal(1, site.Resets);

        var element = DispatchProxy.Create<IPublishedElement, Unused>();
        Assert.Same(element, decorated.CreateModel(element));
        Assert.Same(element, Assert.Single(site.Created));
        Assert.Equal(typeof(RebuildingFactory), decorated.MapModelType(typeof(SiteFactory)));
    }

    [Fact]
    public void A_model_factory_with_fixed_models_is_decorated_as_one()
    {
        var site = new SiteFactory();
        var decorated = Decorated(site);

        Assert.IsNotAssignableFrom<IAutoPublishedModelFactory>(decorated);
        var element = DispatchProxy.Create<IPublishedElement, Unused>();
        Assert.Same(element, decorated.CreateModel(element));
        Assert.Same(element, Assert.Single(site.Created));
    }

    private static IPublishedModelFactory Decorated(IPublishedModelFactory site)
    {
        var services = new ServiceCollection();
        services.AddSingleton(site);
        services.AddSingleton(new LanguageFallbacks(Languages(() => []), new Variations()));
        services.AddSingleton(DispatchProxy.Create<IPreviewService, Unused>());
        new FallbackNameRegistration().RegisterWith(services);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        return provider.GetRequiredService<IPublishedModelFactory>();
    }

    private static ILanguageService Languages(Func<IEnumerable<ILanguage>> read)
    {
        var service = DispatchProxy.Create<ILanguageService, LanguageReads>();
        ((LanguageReads)(object)service).Read = read;
        return service;
    }

    // Answers GetAllAsync alone: the package reads the languages through nothing else.
    internal class LanguageReads : DispatchProxy
    {
        public Func<IEnumerable<ILanguage>> Read { get; set; } = () => [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == nameof(ILanguageService.GetAllAsync)
                ? Task.FromResult(Read())
                : throw new NotSupportedException(targetMethod?.Name);
    }

    internal class Unused : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class Variations : IVariationContextAccessor
    {
        public VariationContext? VariationContext { get; set; }
    }

    private class SiteFactory : IPublishedModelFactory
    {
        public List<IPublishedElement> Created { get; } = [];
        public IPublishedElement CreateModel(IPublishedElement element)
        {
            Created.Add(element);
            return element;
        }
        public IList? CreateModelList(string? alias) => null;
        public Type GetModelType(string? alias) => GetType();
        public Type MapModelType(Type type) => GetType();
    }

    private sealed class RebuildingFactory : SiteFactory, IAutoPublishedModelFactory
    {
        public int Resets { get; private set; }
        public object SyncRoot { get; } = new();
        public bool Enabled => true;
        public void Reset() => Resets++;
    }
}

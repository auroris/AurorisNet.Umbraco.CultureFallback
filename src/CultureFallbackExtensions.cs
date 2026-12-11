using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Notifications;

namespace AurorisNet.Umbraco.CultureFallback;

/// <summary>Applies the configured language fallback chain to published Umbraco content.</summary>
public sealed class CultureFallbackComposer : IComposer
{
    /// <inheritdoc />
    public void Compose(IUmbracoBuilder builder) => builder.AddCultureFallback();
}

/// <summary>Registers language fallback services with the Umbraco builder.</summary>
public static class CultureFallbackExtensions
{
    /// <summary>Registers fallback URL resolution, publication filtering and property values once.</summary>
    public static IUmbracoBuilder AddCultureFallback(this IUmbracoBuilder builder)
    {
        if (builder.Services.Any(service => service.ServiceType == typeof(CultureFallback))) return builder;
        // The value fallback depends on the language settings alone: Umbraco's content cache needs it to build content.
        builder.Services.AddSingleton<LanguageFallbacks>();
        builder.Services.AddSingleton<CultureFallback>();
        builder.WithCollectionBuilder<FallbackNameRegistration>();
        builder.AddNotificationHandler<LanguageCacheRefresherNotification, LanguageFallbacksRefresh>();
        builder.AddNotificationHandler<LanguageCacheRefresherNotification, BackgroundSegmentsRefresh>();
        builder.AddNotificationHandler<ContentCacheRefresherNotification, BackgroundSegmentsRefresh>();
        Decorate<global::Umbraco.Cms.Core.Models.PublishedContent.IPublishedValueFallback>(builder.Services, (native, services) =>
            new CultureValueFallback(native, services.GetRequiredService<LanguageFallbacks>()));
        Decorate<global::Umbraco.Cms.Core.Services.Navigation.IPublishedContentStatusFilteringService>(builder.Services, (native, services) =>
            new CultureFallbackStatusFilter(native, services.GetRequiredService<CultureFallback>(),
                services.GetRequiredService<global::Umbraco.Cms.Core.Services.IPreviewService>(),
                services.GetRequiredService<global::Umbraco.Cms.Core.PublishedCache.IPublishedContentCache>()));
        builder.UrlProviders().InsertAfter<global::Umbraco.Cms.Core.Routing.DefaultUrlProvider, CultureFallbackUrlProvider>();
        builder.ContentFinders().InsertAfter<global::Umbraco.Cms.Core.Routing.ContentFinderByUrl, CultureFallbackContentFinder>();
        return builder;
    }

    /// <summary>Wraps the last registration of <typeparamref name="T"/>, keeping its lifetime.</summary>
    internal static void Decorate<T>(IServiceCollection services, Func<T, IServiceProvider, T> decorate) where T : class
    {
        var registration = services.Last(service => service.ServiceType == typeof(T) && !service.IsKeyedService);
        // Keep the site's original service container-owned so scoped/disposable providers are released normally.
        var native = registration.ImplementationInstance is { } instance
            ? ServiceDescriptor.KeyedSingleton(typeof(T), registration, instance)
            : registration.ImplementationFactory is { } factory
                ? ServiceDescriptor.DescribeKeyed(typeof(T), registration, (provider, _) => factory(provider), registration.Lifetime)
                : ServiceDescriptor.DescribeKeyed(typeof(T), registration, registration.ImplementationType!, registration.Lifetime);
        services[services.IndexOf(registration)] = ServiceDescriptor.Describe(typeof(T), provider =>
            decorate(provider.GetRequiredKeyedService<T>(registration), provider), registration.Lifetime);
        services.Add(native);
    }
}

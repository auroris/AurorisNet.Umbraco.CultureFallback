using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.PublishedCache;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.Navigation;
using SiblingSegments = System.Collections.Concurrent.ConcurrentDictionary<(string Culture, System.Guid Parent), System.Collections.Generic.Dictionary<System.Guid, string>>;

namespace AurorisNet.Umbraco.CultureFallback;

/// <summary>
/// The language a page or a property value is shown in when a view asks for it in <paramref name="Requested"/>. Returned
/// by <see cref="LanguageFallbacks.PageLanguage"/> and <see cref="LanguageFallbacks.ValueLanguage"/>.
/// </summary>
/// <param name="Requested">The culture asked for, or null when the request has none.</param>
/// <param name="Culture">
/// The culture the text comes from, or null when none of the requested culture's languages has it. It is
/// <paramref name="Requested"/> for text that is the same in every language, because Umbraco does not record its language.
/// </param>
public readonly record struct ServedLanguage(string? Requested, string? Culture)
{
    /// <summary>Whether the text comes from a fallback language instead of the requested culture.</summary>
    public bool IsFallback => Culture is not null && !string.Equals(Culture, Requested, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The value for an HTML <c>lang</c> attribute: the fallback language, or null when the text is in the requested
    /// culture, which the page already declares. Razor leaves out an attribute whose value is null.
    /// </summary>
    public string? Lang => IsFallback ? Culture : null;
}

/// <summary>
/// Which cultures fall back to other languages, read from Umbraco's language settings: every culture other than the
/// default whose language names a fallback language. The languages are read on first use and again after a change.
/// </summary>
public sealed class LanguageFallbacks(ILanguageService languages, IVariationContextAccessor variations)
{
    private Task<IReadOnlyDictionary<string, string[]>>? chains;
    private readonly Lock refreshLock = new();

    /// <summary>
    /// The culture followed by the languages it falls back to, in order, or empty when the culture is the default or
    /// names no fallback. Without <paramref name="culture"/>, the culture of the current request.
    /// </summary>
    public IReadOnlyList<string> Chain(string? culture = null)
    {
        culture ??= variations.VariationContext?.Culture;
        if (string.IsNullOrEmpty(culture)) return [];
        var read = Volatile.Read(ref chains);
        if (read is null)
        {
            lock (refreshLock) read = chains ??= ReadAsync();
        }
        try
        {
            var known = read.GetAwaiter().GetResult();
            return known.TryGetValue(culture, out var chain) ? chain : [];
        }
        catch
        {
            Interlocked.CompareExchange(ref chains, null, read);
            throw;
        }
    }

    private async Task<IReadOnlyDictionary<string, string[]>> ReadAsync()
        => Chains((await languages.GetAllAsync().ConfigureAwait(false))
            .Select(language => (language.IsoCode, language.IsDefault, language.FallbackIsoCode)));

    /// <summary>Whether <paramref name="culture"/>, or the request's culture, falls back to another language.</summary>
    public bool Applies(string? culture = null) => Chain(culture).Count > 0;

    /// <summary>The page name in the requested culture, or the first available name in its fallback chain.</summary>
    public string GetName(IPublishedContent content, string? culture = null)
    {
        var name = content.Name(variations, culture);
        if (name.Length > 0) return name;
        return Chain(culture).Skip(1).Select(language => content.Name(variations, language))
            .FirstOrDefault(candidate => candidate.Length > 0) ?? name;
    }

    /// <summary>
    /// The language a page is served in when <paramref name="culture"/>, or the request's culture, is asked for: the first
    /// language of the culture's fallback chain that the page has. <see cref="GetName"/> takes the page's name from the same
    /// language. A published page has the languages it is published in. A draft, which a preview shows, has every language
    /// it was given a name in. A page that does not vary by culture counts as being in the requested culture.
    /// </summary>
    public ServedLanguage PageLanguage(IPublishedContent content, string? culture = null)
        => Served(culture, content.ContentType.VariesByCulture(), content.Cultures.ContainsKey);

    /// <summary>
    /// The language that <c>Value(alias)</c> reads a property in when <paramref name="culture"/>, or the request's culture,
    /// is asked for: the first language of the culture's fallback chain that has a value. One empty property can fall back on
    /// a page that is otherwise translated. A property that does not vary by culture counts as being in the requested
    /// culture. A read that names its own fallback policy does not follow the chain, and this does not describe it.
    /// </summary>
    public ServedLanguage ValueLanguage(IPublishedElement content, string alias, string? culture = null)
        // Umbraco reads the request's segment first and then the value outside any segment.
        => content.GetProperty(alias) is { } property
            ? Served(culture, property.PropertyType.VariesByCulture(), language => property.HasValue(language) || property.HasValue(language, ""))
            : Served(culture, true, _ => false);

    private ServedLanguage Served(string? culture, bool varies, Func<string, bool> has)
    {
        culture ??= variations.VariationContext?.Culture;
        if (string.IsNullOrEmpty(culture)) return default;
        if (!varies) return new(culture, culture);
        var chain = Chain(culture);
        return new(culture, chain.Count == 0 ? has(culture) ? culture : null : chain.FirstOrDefault(has));
    }

    /// <summary>Forgets the languages read so far; the next call reads them again.</summary>
    internal void Reset()
    {
        lock (refreshLock) chains = null;
    }

    /// <summary>
    /// For each culture other than the default whose language names a fallback, the culture followed by its fallback
    /// languages in order. The chain stops at a language without a fallback, at an unknown language and at a loop.
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> Chains(IEnumerable<(string IsoCode, bool IsDefault, string? FallbackIsoCode)> languages)
    {
        var byCode = new Dictionary<string, (string IsoCode, bool IsDefault, string? FallbackIsoCode)>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in languages) byCode[language.IsoCode] = language;
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in byCode.Values.Where(language => !language.IsDefault))
        {
            var chain = new List<string> { language.IsoCode };
            for (var next = language.FallbackIsoCode;
                 next is not null && byCode.TryGetValue(next, out var fallback) && !chain.Contains(fallback.IsoCode, StringComparer.OrdinalIgnoreCase);
                 next = fallback.FallbackIsoCode)
                chain.Add(fallback.IsoCode);
            if (chain.Count > 1) result[language.IsoCode] = [.. chain];
        }
        return result;
    }
}

/// <summary>Reads the languages again after one is saved or deleted on any server.</summary>
public sealed class LanguageFallbacksRefresh(LanguageFallbacks fallbacks) : INotificationHandler<LanguageCacheRefresherNotification>
{
    /// <inheritdoc />
    public void Handle(LanguageCacheRefresherNotification notification) => fallbacks.Reset();
}

internal sealed class BackgroundSegmentsRefresh(CultureFallback fallback) :
    INotificationHandler<ContentCacheRefresherNotification>, INotificationHandler<LanguageCacheRefresherNotification>
{
    public void Handle(ContentCacheRefresherNotification notification) => fallback.ResetBackgroundSegments();
    public void Handle(LanguageCacheRefresherNotification notification) => fallback.ResetBackgroundSegments();
}

/// <summary>
/// Serves a missing translation from the language the culture's Umbraco language falls back to (see
/// <see cref="LanguageFallbacks"/>). A page keeps its own URL segment and published content in that culture; a page
/// published only in a fallback language is served under the culture's domain, with the fallback language's segment
/// and content. Drafts stay unpublished in every culture.
/// </summary>
public sealed class CultureFallback(LanguageFallbacks languages, IDocumentNavigationQueryService navigation,
    IDocumentPublishStatusQueryService status, IDocumentUrlService segments, IDomainCache domains,
    IIdKeyMap ids, IHttpContextAccessor http, ISiteDomainMapper domainMapper, UriUtility uriUtility,
    IOptionsMonitor<RequestHandlerSettings> requestSettings)
{
    // The sibling segments allocated so far, kept for each HttpContext object and, outside a request, for the
    // application. An entry does not end with its request: the server can reuse a context object for later requests on
    // the same connection, so the segments stay until ResetBackgroundSegments clears them.
    private readonly ConditionalWeakTable<HttpContext, SiblingSegments> contextSegments = new();
    private volatile SiblingSegments backgroundSegments = new();

    /// <summary>
    /// Forgets every allocated sibling segment, those kept for a context object too. Runs after content or a language
    /// changes on any server, which is the only thing that ends them.
    /// </summary>
    internal void ResetBackgroundSegments()
    {
        backgroundSegments = new();
        contextSegments.Clear();
    }

    /// <inheritdoc cref="LanguageFallbacks.Chain"/>
    public IReadOnlyList<string> Chain(string? culture = null) => languages.Chain(culture);

    /// <summary>The request's site address, for <see cref="Route"/>.</summary>
    public Uri Current => http.HttpContext is { Request.Scheme.Length: > 0, Request.Host.HasValue: true } context
        ? new Uri($"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}/") : new Uri("http://localhost/");

    /// <summary>The first culture of <paramref name="chain"/> the page is published in, or null.</summary>
    private string? ServedFrom(Guid key, IReadOnlyList<string> chain) => chain.FirstOrDefault(culture => status.IsPublished(key, culture));

    /// <summary>
    /// The page's URL segment in <paramref name="culture"/>: its own when it is published in that culture, otherwise
    /// the segment of the language it is served from, made unique among its siblings by <see cref="AllocateSegments"/>.
    /// </summary>
    public string? Segment(Guid key, string culture)
    {
        var chain = Chain(culture);
        if (chain.Count == 0) return segments.GetUrlSegment(key, culture, false);
        if (status.IsPublished(key, chain[0])) return segments.GetUrlSegment(key, chain[0], false);
        if (!navigation.TryGetParentKey(key, out var parent) || parent is null)
            return ServedFrom(key, chain) is { } root ? segments.GetUrlSegment(key, root, false) : null;
        var known = http.HttpContext is { } context ? contextSegments.GetOrCreateValue(context) : backgroundSegments;
        var mapped = known.GetOrAdd((chain[0], parent.Value), group =>
        {
            if (!navigation.TryGetChildrenKeys(group.Parent, out var children)) return [];
            return AllocateSegments(children.Select(child => (Key: child, Culture: ServedFrom(child, chain)))
                .Where(child => child.Culture is not null)
                .Select(child => (child.Key, segments.GetUrlSegment(child.Key, child.Culture!, false),
                    string.Equals(child.Culture, chain[0], StringComparison.OrdinalIgnoreCase) ? null : child.Culture)));
        });
        return mapped.GetValueOrDefault(key);
    }

    /// <summary>
    /// Gives each sibling a unique segment. A translated page (<c>FallbackCulture</c> null) keeps its own segment.
    /// A page served from a fallback language keeps that language's segment unless an earlier sibling holds it; it
    /// then gets the segment with the language's code appended, numbered past any sibling's own segment.
    /// </summary>
    public static Dictionary<Guid, string> AllocateSegments(IEnumerable<(Guid Key, string? Segment, string? FallbackCulture)> siblings)
    {
        var nodes = siblings.Where(n => !string.IsNullOrEmpty(n.Segment))
            .OrderBy(n => n.FallbackCulture is null ? 0 : 1).ThenBy(n => n.Key).ToArray();
        var reserved = nodes.Select(n => n.Segment!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<Guid, string>();
        foreach (var node in nodes)
        {
            var slug = node.Segment!;
            if (node.FallbackCulture is not null && assigned.Contains(slug))
            {
                // A published translation owns its own URL. Keep every other sibling's own segment available too.
                var suffix = slug + "-" + node.FallbackCulture.ToLowerInvariant();
                slug = suffix;
                for (var i = 2; reserved.Contains(slug) || assigned.Contains(slug); i++) slug = suffix + "-" + i;
            }
            assigned.Add(slug);
            result.Add(node.Key, slug);
        }
        return result;
    }

    /// <summary>Whether the page has a URL in <paramref name="culture"/> on the current request's site.</summary>
    public bool CanServe(Guid key, string culture) => Route(key, culture, Current) is not null;

    /// <summary>
    /// The page's URL in <paramref name="culture"/>, beneath the nearest domain assigned to that culture, or null when
    /// no such domain covers the page, the page or an ancestor below that domain is published in none of the culture's
    /// languages, or a segment is missing.
    /// </summary>
    public Uri? Route(Guid key, string culture, Uri current) => Resolve(key, culture, current, out _);

    /// <summary>
    /// Whether the page is available through a domain assigned to <paramref name="culture"/>.
    /// </summary>
    public bool IsAvailable(Guid key, string culture) => CanServe(key, culture);

    internal Uri? Resolve(Guid key, string culture, Uri current, out bool covered)
    {
        covered = false;
        var chain = Chain(culture);
        if (chain.Count == 0 || !navigation.TryGetAncestorsOrSelfKeys(key, out var ancestry)) return null;
        var path = new List<Guid>();
        foreach (var ancestor in ancestry)
        {
            var id = ids.GetIdForKey(ancestor, UmbracoObjectTypes.Document);
            if (!id.Success) return null;
            var assigned = domains.GetAssigned(id.Result)
                .Where(domain => string.Equals(domain.Culture, chain[0], StringComparison.OrdinalIgnoreCase)).ToArray();
            if (assigned.Length == 0)
            {
                path.Add(ancestor);
                continue;
            }
            covered = true;
            var domain = DomainUtilities.SelectDomain(assigned, current, chain[0], domains.DefaultCulture, domainMapper.MapDomain);
            if (domain is null || ServedFrom(ancestor, chain) is null) return null;
            path.Reverse();
            var pieces = path.Select(node => Segment(node, chain[0])).ToArray();
            if (pieces.Any(string.IsNullOrWhiteSpace)) return null;
            var route = string.Join("/", pieces.Select(piece => Uri.EscapeDataString(piece!)));
            var url = domain.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (route.Length > 0) url += "/" + route;
            return uriUtility.UriFromUmbraco(new Uri(url), requestSettings.CurrentValue);
        }
        return null;
    }
}

/// <summary>Gives every page a URL in a culture with a fallback language, beneath the culture's domain.</summary>
public sealed class CultureFallbackUrlProvider(CultureFallback fallback) : IUrlProvider
{
    /// <inheritdoc />
    public string Alias => "appHostCultureFallback";

    /// <inheritdoc />
    public UrlInfo? GetUrl(IPublishedContent content, UrlMode mode, string? culture, Uri current)
    {
        var chain = fallback.Chain(culture);
        if (chain.Count == 0 || fallback.Route(content.Key, chain[0], current) is not { } uri) return null;
        var absolute = mode == UrlMode.Absolute || (mode != UrlMode.Relative
            && uri.GetLeftPart(UriPartial.Authority) != current.GetLeftPart(UriPartial.Authority));
        var url = absolute ? uri.AbsoluteUri : uri.PathAndQuery;
        return UrlInfo.AsUrl(url, Alias, chain[0]);
    }

    /// <inheritdoc />
    public IEnumerable<UrlInfo> GetOtherUrls(int id, Uri current) => [];

    /// <inheritdoc />
    public Task<UrlInfo?> GetPreviewUrlAsync(IContent content, string? culture, string? segment) => Task.FromResult<UrlInfo?>(null);
}

/// <summary>
/// Finds a page by the URL <see cref="CultureFallback"/> gives it, after Umbraco's own lookup by URL found none: under
/// a domain of a culture with a fallback language, each segment selects the one sibling that holds it.
/// </summary>
public sealed class CultureFallbackContentFinder(CultureFallback fallback, IDocumentNavigationQueryService navigation,
    IPublishedContentCache cache) : IContentFinder
{
    /// <inheritdoc />
    public Task<bool> TryFindContent(IPublishedRequestBuilder request)
    {
        var chain = fallback.Chain(request.Culture ?? "");
        if (chain.Count == 0 || request.Domain is null) return Task.FromResult(false);
        var culture = chain[0];
        var node = cache.GetById(false, request.Domain.ContentId);
        if (node is null) return Task.FromResult(false);
        var path = DomainUtilities.PathRelativeToDomain(request.Domain.Uri, request.AbsolutePathDecoded);
        foreach (var piece in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!navigation.TryGetChildrenKeys(node.Key, out var children)) return Task.FromResult(false);
            var matches = children.Where(key => string.Equals(fallback.Segment(key, culture), piece, StringComparison.OrdinalIgnoreCase)
                && fallback.CanServe(key, culture)).Take(2).ToArray();
            if (matches.Length != 1) return Task.FromResult(false);
            node = cache.GetById(false, matches[0]);
            if (node is null) return Task.FromResult(false);
        }
        if (!fallback.CanServe(node.Key, culture)) return Task.FromResult(false);
        request.SetPublishedContent(node);
        return Task.FromResult(true);
    }
}

/// <summary>
/// Lists, in a culture with a fallback language, the pages <see cref="CultureFallback"/> serves, so navigation follows
/// the same rules as the routes. Other cultures and previews keep Umbraco's filtering; drafts stay unlisted.
/// </summary>
public sealed class CultureFallbackStatusFilter(IPublishedContentStatusFilteringService native,
    CultureFallback fallback, IPreviewService preview, IPublishedContentCache cache) : IPublishedContentStatusFilteringService
{
    /// <inheritdoc />
    public IEnumerable<IPublishedContent> FilterAvailable(IEnumerable<Guid> candidateKeys, string? culture)
    {
        var chain = fallback.Chain(culture);
        if (chain.Count == 0 || preview.IsInPreview()) return native.FilterAvailable(candidateKeys, culture);
        return FilterWithFallback(candidateKeys, chain[0]);
    }

    private IEnumerable<IPublishedContent> FilterWithFallback(IEnumerable<Guid> candidateKeys, string culture)
    {
        var current = fallback.Current;
        foreach (var key in candidateKeys)
        {
            if (fallback.Resolve(key, culture, current, out var covered) is not null)
            {
                if (cache.GetById(false, key) is { } content) yield return content;
            }
            else if (!covered)
            {
                foreach (var content in native.FilterAvailable([key], culture)) yield return content;
            }
        }
    }

    // Umbraco's navigation extensions still call this member, which has no default implementation.
    /// <inheritdoc />
    public IEnumerable<IPublishedContent> Unfiltered(IEnumerable<Guid> candidateKeys)
        => candidateKeys.Select(key => cache.GetById(preview.IsInPreview(), key)).OfType<IPublishedContent>();
}

/// <summary>
/// Makes the language fallback the default for property reads in a culture with a fallback language, so a value
/// missing in that culture comes from its fallback language. A read that names its own fallback keeps it.
/// </summary>
public sealed class CultureValueFallback(IPublishedValueFallback native, LanguageFallbacks cultures) : IPublishedValueFallback
{
    private Fallback Policy(Fallback requested, string? culture) => !requested.HasPolicies && cultures.Applies(culture)
        ? Fallback.ToLanguage : requested;

    /// <inheritdoc />
    public bool TryGetValue(IPublishedProperty property, string? culture, string? segment, Fallback fallback, object? defaultValue, out object? value)
        => native.TryGetValue(property, culture, segment, Policy(fallback, culture), defaultValue, out value);
    /// <inheritdoc />
    public bool TryGetValue<T>(IPublishedProperty property, string? culture, string? segment, Fallback fallback, T? defaultValue, out T? value)
        => native.TryGetValue(property, culture, segment, Policy(fallback, culture), defaultValue, out value);
    /// <inheritdoc />
    public bool TryGetValue(IPublishedElement content, string alias, string? culture, string? segment, Fallback fallback, object? defaultValue, out object? value)
        => native.TryGetValue(content, alias, culture, segment, Policy(fallback, culture), defaultValue, out value);
    /// <inheritdoc />
    public bool TryGetValue<T>(IPublishedElement content, string alias, string? culture, string? segment, Fallback fallback, T? defaultValue, out T? value)
        => native.TryGetValue(content, alias, culture, segment, Policy(fallback, culture), defaultValue, out value);
    /// <inheritdoc />
    public bool TryGetValue(IPublishedContent content, string alias, string? culture, string? segment, Fallback fallback, object? defaultValue, out object? value, out IPublishedProperty? noValueProperty)
        => native.TryGetValue(content, alias, culture, segment, Policy(fallback, culture), defaultValue, out value, out noValueProperty);
    /// <inheritdoc />
    public bool TryGetValue<T>(IPublishedContent content, string alias, string? culture, string? segment, Fallback fallback, T defaultValue, out T? value, out IPublishedProperty? noValueProperty)
        => native.TryGetValue(content, alias, culture, segment, Policy(fallback, culture), defaultValue, out value, out noValueProperty);
    /// <inheritdoc />
    public IDisposable? EnterFallbackScope(Fallback fallback) => native.EnterFallbackScope(fallback);
}

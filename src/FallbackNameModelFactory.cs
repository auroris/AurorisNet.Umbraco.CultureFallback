using System.Collections;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.Umbraco.CultureFallback;

// ModelsBuilder and site composers can replace the model factory. Decorate the final registration at Build().
internal sealed class FallbackNameRegistration : ICollectionBuilder
{
    public void RegisterWith(IServiceCollection services) =>
        CultureFallbackExtensions.Decorate<IPublishedModelFactory>(services, (native, provider) =>
        {
            var languages = provider.GetRequiredService<LanguageFallbacks>();
            var preview = provider.GetRequiredService<IPreviewService>();
            return native is IAutoPublishedModelFactory live
                ? new LiveFallbackNameModelFactory(live, languages, preview)
                : new FallbackNameModelFactory(native, languages, preview);
        });
}

internal class FallbackNameModelFactory(IPublishedModelFactory native, LanguageFallbacks languages, IPreviewService preview)
    : IPublishedModelFactory
{
    public IPublishedElement CreateModel(IPublishedElement element)
    {
        // Wrap before ModelsBuilder creates the site's CLR type. The cached model reads Name in the caller's culture.
        if (element is IPublishedContent { ItemType: PublishedItemType.Content } content && content.ContentType.VariesByCulture())
            element = new FallbackNameContent(content, languages, preview);
        return native.CreateModel(element);
    }

    public IList? CreateModelList(string? alias) => native.CreateModelList(alias);
    public Type GetModelType(string? alias) => native.GetModelType(alias);
    public Type MapModelType(Type type) => native.MapModelType(type);

    private sealed class FallbackNameContent(IPublishedContent content, LanguageFallbacks languages, IPreviewService preview)
        : PublishedContentWrapped(content)
    {
        public override string Name
        {
            get
            {
                var name = base.Name;
                return name.Length > 0 || preview.IsInPreview() ? name : languages.GetName(Unwrap());
            }
        }
    }
}

internal sealed class LiveFallbackNameModelFactory(IAutoPublishedModelFactory native, LanguageFallbacks languages, IPreviewService preview)
    : FallbackNameModelFactory(native, languages, preview), IAutoPublishedModelFactory
{
    public object SyncRoot => native.SyncRoot;
    public bool Enabled => native.Enabled;
    public void Reset() => native.Reset();
}

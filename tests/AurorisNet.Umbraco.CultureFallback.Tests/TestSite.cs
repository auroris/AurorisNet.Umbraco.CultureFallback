using System.Reflection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace AurorisNet.Umbraco.CultureFallback.Tests;

/// <summary>A normally composed Umbraco installation with SQLite, a physical Views folder and an isolated host.</summary>
internal sealed class TestSite(WebApplication application, string root) : IAsyncDisposable
{
    public Uri Address { get; } = new(application.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    public IServiceScope CreateScope() => application.Services.CreateScope();

    public static async Task<TestSite> StartAsync(string prefix, bool addTrailingSlash, string modelsMode, CancellationToken cancellationToken)
    {
        var root = Directory.CreateTempSubdirectory("culture-fallback-test-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "wwwroot"));
        Directory.CreateDirectory(Path.Combine(root, "Views"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(TestSite).Assembly.GetName().Name,
            ContentRootPath = root,
            EnvironmentName = "Development",
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.WebHost.UseSetting(WebHostDefaults.StaticWebAssetsKey,
            Path.Combine(AppContext.BaseDirectory, typeof(TestSite).Assembly.GetName().Name + ".staticwebassets.runtime.json"));
        builder.WebHost.UseStaticWebAssets();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:umbracoDbDSN"] = $"Data Source={Path.Combine(root, "umbraco.db")};Pooling=False",
            ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
            ["Umbraco:CMS:InstallDefaultData:Languages:InstallData"] = "Values",
            ["Umbraco:CMS:InstallDefaultData:Languages:Values:0"] = "en",
            ["Umbraco:CMS:Global:Id"] = Guid.NewGuid().ToString(),
            ["Umbraco:CMS:ModelsBuilder:ModelsMode"] = modelsMode,
            ["Umbraco:CMS:WebRouting:ApplicationUrlDetection"] = "FirstRequest",
            ["Umbraco:CMS:Hosting:ApplicationVirtualPath"] = prefix,
            ["Umbraco:CMS:RequestHandler:AddTrailingSlash"] = addTrailingSlash.ToString(),
            ["Umbraco:CMS:TypeFinder:AdditionalAssemblyExclusionEntries:0"] = "xunit.",
            ["Umbraco:CMS:Unattended:InstallUnattended"] = "true",
            ["Umbraco:CMS:Unattended:UnattendedUserName"] = "Test administrator",
            ["Umbraco:CMS:Unattended:UnattendedUserEmail"] = "admin@example.test",
            ["Umbraco:CMS:Unattended:UnattendedUserPassword"] = Guid.NewGuid().ToString("N") + "aA!2",
        });
        builder.CreateUmbracoBuilder().AddBackOffice().AddWebsite().AddComposers().Build();
        var app = builder.Build();
        var site = default(TestSite);
        try
        {
            await app.BootUmbracoAsync();
            if (prefix.Length > 0) app.UsePathBase(prefix);
            app.UseUmbraco().WithMiddleware(u => { u.UseBackOffice(); u.UseWebsite(); })
                .WithEndpoints(u => { u.UseBackOfficeEndpoints(); u.UseWebsiteEndpoints(); });
            await app.StartAsync(cancellationToken);
            site = new TestSite(app, root);
            var installer = app.Services.GetServices<IHostedService>().OfType<BackgroundService>()
                .SingleOrDefault(s => s.GetType().Name == "UnattendedUpgradeBackgroundService");
            if (installer?.ExecuteTask is { } install) await install.WaitAsync(TimeSpan.FromMinutes(3), cancellationToken);
            var runtime = app.Services.GetRequiredService<IRuntimeState>();
            Assert.True(runtime.Level == RuntimeLevel.Run, runtime.BootFailedException?.ToString() ?? runtime.Level.ToString());
            return site;
        }
        catch
        {
            if (site is not null) await site.DisposeAsync();
            else { await app.DisposeAsync(); Directory.Delete(root, true); }
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await application.StopAsync();
        await application.DisposeAsync();
        await Serilog.Log.CloseAndFlushAsync();
        // Umbraco keeps published-content helper services statically between test hosts.
        typeof(FriendlyPublishedContentExtensions).GetMethod("Reset", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
        Directory.Delete(root, true);
    }
}

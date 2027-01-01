using System.Reflection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Sync;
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
            // Umbraco's background jobs write to the database while a test runs, which can stall a site on SQLite.
            ["Umbraco:CMS:DistributedJobs:Delay"] = "01:00:00",
            ["Umbraco:CMS:Global:DatabaseServerMessenger:TimeBetweenSyncOperations"] = "01:00:00",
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
        // A single server writes no server registration. Umbraco otherwise writes one 15 seconds after the start, whatever the
        // settings say, and on SQLite a write between a test's read and its next write stops that test for ten minutes.
        builder.Services.Replace(ServiceDescriptor.Singleton<IServerRoleAccessor, SingleServerRoleAccessor>());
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
            else { await app.DisposeAsync(); await DeleteAsync(root); }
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
        await DeleteAsync(root);
    }

    /// <summary>
    /// Deletes the site's folder. A file can stay locked for a moment after the host stops, on Windows above all, so a
    /// refused delete is tried again a few times before it fails the test.
    /// </summary>
    private static async Task DeleteAsync(string folder)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(folder, true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 5)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }
}

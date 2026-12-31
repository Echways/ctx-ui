using System.Runtime.Loader;
using Microsoft.Extensions.FileProviders;
using Enfilade;
using CtxUi.Extensions;
using CtxUi.Server.Api;

namespace CtxUi.Server.Extensions;

public static class ExtensionPipeline
{
    private const string Assets = "wwwroot";

    internal static void Register(PanelLayout layout, IServiceCollection services, ExtensionCatalog catalog,
        IConfiguration section)
    {
        var panel = new EnfiladeBuilder(services);
        foreach (var extension in catalog.Loaded)
        {
            var manifest = extension.Manifest;
            ServiceRegistration.CreatePrivateDirectory(extension.DataDirectory);
            var editor = layout.EditorFor(manifest.Assembly);
            panel.AddComponentVersion(manifest.Name, manifest.Version);
            layout.AddPages(extension.Entry.GetType().Assembly);
            try
            {
                extension.Entry.Register(new ExtensionContext(
                    manifest.Id,
                    editor,
                    services,
                    section.GetSection($"Extensions:{manifest.Id}"),
                    extension.DataDirectory));
            }
            catch (Exception failure)
            {
                throw Failed(manifest.Id, failure);
            }

            if (File.Exists(Path.Combine(extension.Directory, Assets, $"{manifest.Assembly}.styles.css")))
                editor.AddStylesheet($"{manifest.Assembly}.styles.css");
        }
    }

    public static IApplicationBuilder UseExtensionAssets(this IApplicationBuilder app, ExtensionCatalog catalog)
    {
        foreach (var extension in catalog.Loaded)
        {
            var assets = Path.Combine(extension.Directory, Assets);
            if (Directory.Exists(assets))
                app.UseStaticFiles(new StaticFileOptions
                {
                    FileProvider = new PhysicalFileProvider(assets),
                    RequestPath = $"/_content/{extension.Manifest.Assembly}"
                });
        }

        return app;
    }

    public static WebApplication MapExtensionEndpoints(this WebApplication app, ExtensionCatalog catalog)
    {
        foreach (var extension in catalog.Loaded)
        {
            var group = app.MapGroup($"/extensions/{extension.Manifest.Id}")
                .RequireAuthorization(ApiServices.ExtensionsPolicy);
            try
            {
                extension.Entry.MapEndpoints(group);
            }
            catch (Exception failure)
            {
                throw Failed(extension.Manifest.Id, failure);
            }
        }

        return app;
    }

    public static async Task InitializeExtensionsAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        foreach (var initializer in scope.ServiceProvider.GetServices<IExtensionInitializer>())
            try
            {
                await initializer.InitializeAsync(ct);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                throw Failed(OwnerOf(initializer), failure);
            }
    }

    private static string OwnerOf(IExtensionInitializer initializer)
    {
        var type = initializer.GetType();
        return type.GetGenericArguments().Prepend(type)
            .Select(candidate => AssemblyLoadContext.GetLoadContext(candidate.Assembly))
            .OfType<ExtensionLoadContext>()
            .FirstOrDefault()?.Name ?? type.FullName!;
    }

    internal static InvalidOperationException Failed(string id, Exception failure)
    {
        return new InvalidOperationException(string.Format(ServerText.ExtensionStartFailed, id, failure.Message),
            failure);
    }
}

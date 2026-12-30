using System.Security.Claims;
using CtxUi.Connect;
using CtxUi.Connect.External;
using CtxUi.Core;
using CtxUi.Core.Clients;
using CtxUi.Core.Routing;
using CtxUi.Core.SignIn;
using CtxUi.Extensions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using AccessHandler = System.Func<Microsoft.AspNetCore.Http.HttpContext, CtxUi.Extensions.CabinetIdentity?,
    System.Collections.Generic.IReadOnlyDictionary<string, string>,
    System.Threading.Tasks.Task<(CtxUi.Extensions.CabinetIdentity? Verified, System.Guid? ApprovedStamp, Microsoft.AspNetCore.Http.IResult Result)>>;

namespace CtxUi.Server.Cabinet;

// A verified provider identity is a short-lived first factor, never a cabinet session.
internal static class CabinetAccessFlow
{
    internal const string Key = "CtxUi.Cabinet.Access.v1";
    internal const string Pending = "CtxUi.Cabinet.Pending";
    internal const string Path = "/cabinet/access";
    private const string Complete = "/connect/cabinet-complete";
    private const string Origin = "cabinet_origin";
    private const string Version = "cabinet_binding_version";

    internal static bool Installed(IServiceCollection services) =>
        services.Any(entry => entry.ServiceType == typeof(AccessHandler) && Equals(entry.ServiceKey, Key));

    internal static void Register(IServiceCollection services, CabinetProvider provider)
    {
        services.AddSingleton(provider);
        services.AddAuthentication().AddCookie(Pending, options =>
        {
            options.Cookie.Name = "__Secure-CtxUi.Pending";
            options.Cookie.Path = "/cabinet";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
            options.SlidingExpiration = false;
        });
        services.AddKeyedScoped<Func<Guid, string, CancellationToken, Task<Guid?>>>(Key, (services, _) =>
            async (templateId, name, ct) =>
            {
                var clients = services.GetRequiredService<ClientService>();
                try
                {
                    var template = await clients.GetAsync(templateId, ct);
                    if (template.ExpiresAt <= services.GetRequiredService<TimeProvider>().GetUtcNow())
                        return null;

                    var issued = await clients.AddAsync(name,
                        template.Inbounds.Select(link => link.Inbound!.Slug).ToArray(),
                        template.ExpiresAt, limits: ClientLimits.Of(template), access: ClientAccessPolicy.Of(template),
                        ct: ct);
                    await services.GetRequiredService<IRoutingRefresh>().RefreshAsync(ct);
                    return issued.Client.Id;
                }
                catch (DomainException)
                {
                    return null;
                }
            });
    }

    // Authentication initializes remote handlers before the endpoint delegate runs.
    internal static void RefreshProvider(HttpContext http)
    {
        if (http.Request.Path.StartsWithSegments(Path + "/provider", out var rest)
            && ProviderCatalog.Find(rest.Value?.TrimStart('/')) is { } provider)
            http.RequestServices.GetRequiredService<ProviderOptionsCache>().Refresh(provider.Name);
    }

    internal static void Map(WebApplication app, RouteGroupBuilder root)
    {
        if (!app.Services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(AccessHandler), Key))
            return;

        root.MapGet("/access", HandleAsync);
        root.MapPost("/access", HandleAsync)
            .RequireRateLimiting(CtxUi.Connect.Endpoints.PageEndpoints.SignInPolicy);
        root.MapGet("/access/provider/{name}", Challenge);
        app.MapGet(Complete, (Delegate)CompleteAsync);
    }

    private static IReadOnlyList<ProviderConfig> Enabled(HttpContext http) =>
        http.RequestServices.GetRequiredService<OAuthGate>().IsActive
            ? http.RequestServices.GetRequiredService<ISnapshotSource>().Current.SignIn.Providers
            : [];

    private static string Issuer(ProviderConfig config) =>
        $"urn:ctx-ui:provider:{config.Name}:{Uri.EscapeDataString(config.Issuer ?? "")}:{Uri.EscapeDataString(config.ClientId)}";

    private static IResult Challenge(HttpContext http, string name, CabinetProvider provider)
    {
        if (name == "cabinet" && provider.Issuer.Length > 0)
            return Results.Challenge(new AuthenticationProperties { RedirectUri = http.Request.PathBase + Path },
                [CabinetSession.ProviderScheme]);

        var config = Enabled(http).SingleOrDefault(item => item.Name == name);
        if (config is null)
            return Results.NotFound();

        return Results.Challenge(new AuthenticationProperties
        {
            RedirectUri = http.Request.PathBase + Complete,
            Items = { [Origin] = Issuer(config), [ProviderSchemes.ProviderItem] = name }
        }, [name]);
    }

    private static async Task<IResult> CompleteAsync(HttpContext http)
    {
        var proof = await http.AuthenticateAsync(ProviderSchemes.ExternalScheme);
        await http.SignOutAsync(ProviderSchemes.ExternalScheme);
        if (proof.Principal is null || proof.Properties?.GetString(Origin) is not { } issuer ||
            proof.Properties.GetString(ProviderSchemes.ProviderItem) is not { } name ||
            !Enabled(http).Any(config => config.Name == name && Issuer(config) == issuer) ||
            ExternalIdentityReader.Read(name, proof.Principal) is not { } account)
            return Results.StatusCode(403);

        await http.SignInAsync(Pending, new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("iss", issuer), new Claim("sub", account.Subject)], Pending)));
        return Results.LocalRedirect(http.Request.PathBase + Path);
    }

    private static bool Current(HttpContext http, string issuer, CabinetProvider provider) =>
        issuer == "urn:ctx-ui:email" || (issuer.Length > 0 && issuer == provider.Issuer) ||
        Enabled(http).Any(config => Issuer(config) == issuer);

    private static Task<Guid?> Stamp(HttpContext http, CabinetIdentity identity) =>
        http.RequestServices.GetRequiredKeyedService<Func<CabinetIdentity, CancellationToken, Task<Guid?>>>(Key)
            (identity, http.RequestAborted);

    internal static async Task<bool> IsCurrentAsync(HttpContext http, ClaimsPrincipal? user, CabinetProvider provider)
    {
        return user?.FindFirstValue("iss") is { } issuer && user.FindFirstValue("sub") is { } subject &&
               Current(http, issuer, provider) && Guid.TryParse(user.FindFirstValue(Version), out var stamp) &&
               await Stamp(http, new(issuer, subject)) == stamp;
    }

    private static async Task<IResult> HandleAsync(HttpContext http, IAntiforgery antiforgery, CabinetProvider provider)
    {
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers.XFrameOptions = "DENY";
        if (HttpMethods.IsPost(http.Request.Method))
        {
            if (!http.Request.HasFormContentType || !await antiforgery.IsRequestValidAsync(http))
                return Results.BadRequest();

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form["action"] == "restart")
            {
                await http.SignOutAsync(Pending);
                return Results.LocalRedirect(http.Request.PathBase + Path);
            }
        }

        var pending = (await http.AuthenticateAsync(Pending)).Principal;
        var proof = pending?.FindFirstValue("iss") is { } issuer && Current(http, issuer, provider) &&
                    pending.FindFirstValue("sub") is { } subject ? new CabinetIdentity(issuer, subject) : null;
        var choices = Enabled(http).ToDictionary(config => config.Name,
            config => config.Title ?? ProviderCatalog.Get(config.Name).Title);
        if (provider.Issuer.Length > 0)
            choices.Add("cabinet", new Uri(provider.Issuer).Host);

        var handler = http.RequestServices.GetRequiredKeyedService<AccessHandler>(Key);
        var (verified, approvedStamp, result) = await handler(http, proof, choices);
        if (verified is null)
            return result;

        if ((verified != proof && verified.Issuer != "urn:ctx-ui:email") ||
            await Stamp(http, verified) is not { } stamp || stamp != approvedStamp ||
            await CabinetSession.ResolveAsync(http, verified) is not { } clientId ||
            await Stamp(http, verified) != stamp)
            return Results.StatusCode(403);

        await http.SignOutAsync(Pending);
        await http.SignInAsync(CabinetSession.Scheme, new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("iss", verified.Issuer), new Claim("sub", verified.Subject),
            new Claim(CabinetSession.BindingClaim, clientId.ToString("D")), new Claim(Version, stamp.ToString("D"))
        ], CabinetSession.Scheme)));
        return result;
    }
}

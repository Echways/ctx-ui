using System.Security.Claims;
using CtxUi.Core.Clients;
using CtxUi.Core.Data;
using CtxUi.Core.SignIn;
using CtxUi.Core.Usage;
using CtxUi.Extensions;
using CtxUi.Gateway;
using CtxUi.Server.Extensions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace CtxUi.Server.Cabinet;

internal static class CabinetEndpoints
{
    internal const string Prefix = "/cabinet";
    private const string ProfilePath = Prefix + "/profile";
    private static readonly object CabinetRequest = new();

    internal static void MarkSurface(WebApplication app)
    {
        app.Use(async (http, next) =>
        {
            // Classify the cabinet before the panel gate strips its prefix.
            if (http.Request.Path.StartsWithSegments(Prefix, StringComparison.Ordinal))
            {
                if (TokenPath.Get(http) is not null)
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                CabinetAccessFlow.RefreshProvider(http);
                http.Items[CabinetRequest] = true;
                http.Response.Headers.CacheControl = "no-store";
            }

            await next(http);
        });
    }

    internal static void IsolateSurface(WebApplication app)
    {
        app.Use(async (http, next) =>
        {
            var cabinet = http.Items.ContainsKey(CabinetRequest);
            if (cabinet != (http.GetEndpoint()?.Metadata.GetMetadata<CabinetEndpoint>() is not null))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next(http);
        });
    }

    internal static void Map(WebApplication app, ExtensionCatalog extensions)
    {
        var root = app.MapGroup(Prefix).WithMetadata(new CabinetEndpoint());
        CabinetAccessFlow.Map(app, root);
        root.MapGet("/login", Login);
        root.MapMethods("/callback", [HttpMethods.Get, HttpMethods.Post], () => Results.NotFound());
        var session = root.MapGroup("").RequireAuthorization(CabinetSession.Policy);
        session.MapGet("/antiforgery", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            return Results.Ok(new { tokens.HeaderName, tokens.FormFieldName, tokens.RequestToken });
        });
        session.MapPost("/logout", LogoutAsync);

        var client = root.MapGroup("").RequireAuthorization(CabinetSession.Policy)
            .AddEndpointFilter(AuthorizeClientAsync);
        client.MapGet("", (HttpContext http) => Results.LocalRedirect(http.Request.PathBase + ProfilePath));
        client.MapGet("/profile", (HttpContext http) => Results.Ok(Context(http).Profile));
        client.MapGet("/activity", ActivityAsync);

        foreach (var extension in extensions.Loaded)
        {
            var group = client.MapGroup($"/extensions/{extension.Manifest.Id}");
            try
            {
                extension.Entry.MapCabinet(new CabinetRoutes((method, pattern, handler) =>
                    group.MapMethods(pattern, [method], (Delegate)((HttpContext http) => handler(Context(http), http)))));
            }
            catch (Exception failure)
            {
                throw ExtensionPipeline.Failed(extension.Manifest.Id, failure);
            }
        }
    }

    private static async Task<IResult> ActivityAsync(HttpContext http, UsageStore usage, DeviceService devices,
        TimeProvider clock, CancellationToken ct)
    {
        var id = Context(http).Profile.Id;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var days = await usage.DailyAsync(id, today.AddDays(-6), ct);
        var requests = await usage.RecentAsync(id, 50, ct);
        return Results.Ok(new
        {
            Days = days.Where(day => day.Day <= today),
            Requests = requests.Select(row => new
            {
                row.At,
                row.Method,
                row.Tool,
                row.DurationMs,
                row.Outcome,
                row.Status
            }),
            Devices = await devices.ListActiveAsync(id, ct)
        });
    }

    private static IResult Login(HttpContext http, string? returnUrl)
    {
        if (http.RequestServices.GetService<CabinetProvider>() is not null)
            return Results.LocalRedirect(http.Request.PathBase + CabinetAccessFlow.Path);

        var path = returnUrl?.Split('?', 2)[0];
        var target = path is not null && path.StartsWith(Prefix + "/", StringComparison.OrdinalIgnoreCase)
            && !path.Contains('%') && !path.Contains('\\') && !path.Contains("//", StringComparison.Ordinal)
            && !path.Split('/').Any(segment => segment is "." or "..")
            && !returnUrl!.Any(char.IsControl)
                ? returnUrl
                : ProfilePath;

        return Results.Challenge(new AuthenticationProperties { RedirectUri = http.Request.PathBase + target },
            [CabinetSession.ProviderScheme]);
    }

    private static async Task<IResult> LogoutAsync(HttpContext http, IAntiforgery antiforgery)
    {
        if (!await antiforgery.IsRequestValidAsync(http))
            return Results.BadRequest();

        await http.SignOutAsync(CabinetSession.Scheme);
        // A 204 response to a form submission leaves the private page on screen.
        if (http.Request.Query["confirm"] == "true")
            return Results.Content("""
                <!doctype html>
                <html lang="en">
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Signed out</title>
                <h1>Signed out</h1>
                </html>
                """, "text/html");

        return Results.NoContent();
    }

    private static CabinetContext Context(HttpContext http) => (CabinetContext)http.Items[typeof(CabinetContext)]!;

    private static async ValueTask<object?> AuthorizeClientAsync(EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        if (HttpMethods.IsPost(http.Request.Method)
            && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
            return Results.BadRequest();

        // Authenticate the named scheme explicitly so an operator principal can never supply client claims.
        var principal = (await http.AuthenticateAsync(CabinetSession.Scheme)).Principal;
        if (principal?.FindFirstValue("iss") is not { } issuer
            || principal.FindFirstValue("sub") is not { } subject
            || !Guid.TryParse(principal.FindFirstValue(CabinetSession.BindingClaim), out var sessionClient))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var identity = new CabinetIdentity(issuer, subject);
        if (await CabinetSession.ResolveAsync(http, identity) is not { } id || id != sessionClient)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var db = http.RequestServices.GetRequiredService<CtxUiDbContext>();
        var ct = http.RequestAborted;
        var client = await db.Clients.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        if (client is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var ledger = http.RequestServices.GetRequiredService<QuotaLedger>();
        var periodStart = QuotaPeriod.StartAt(client.PeriodStartedAt, client.ResetEveryDays, now);
        var used = ledger.UsedCalls(id, periodStart, QuotaPeriod.UsedCalls(client, now));
        var access = !client.Enabled ? CabinetAccess.Disabled
            : client.ExpiresAt <= now ? CabinetAccess.Expired
            : used >= client.QuotaCalls ? CabinetAccess.Exhausted
            : CabinetAccess.Active;
        var profile = new CabinetProfile(id, client.Name, access, client.ExpiresAt, client.RatePerMinute,
            client.MaxConcurrency, client.QuotaCalls, client.MaxDevices, client.DirectKey, used,
            QuotaPeriod.NextReset(client.PeriodStartedAt, client.ResetEveryDays, now));
        http.Items[typeof(CabinetContext)] = new CabinetContext(identity, profile);
        return await next(invocation);
    }

    private sealed class CabinetEndpoint;
}

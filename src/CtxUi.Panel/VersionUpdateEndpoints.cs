using System.Net.Sockets;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using CtxUi.Core.Admins;

namespace CtxUi.Panel;

internal static class VersionUpdateEndpoints
{
    internal const string Path = "/version-update";

    public static void MapVersionUpdate(this WebApplication app)
    {
        var update = app.MapGroup(Path)
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = IdentityConstants.ApplicationScheme });

        update.MapGet("/token", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var token = antiforgery.GetAndStoreTokens(context);
            return Results.Json(new { token.HeaderName, token.RequestToken });
        });

        update.MapPost("/", QueueAsync);
    }

    private static async Task<IResult> QueueAsync(HttpContext context, IAntiforgery antiforgery,
        SignInManager<Admin> signIn, SystemdUpdateRequest requests, CancellationToken cancellationToken)
    {
        if (!await antiforgery.IsRequestValidAsync(context))
            return Results.BadRequest();

        if (await signIn.ValidateSecurityStampAsync(context.User) is null)
            return Results.Unauthorized();

        if (!requests.Available)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        try
        {
            await requests.QueueAsync(cancellationToken);
            return Results.Accepted();
        }
        catch (SocketException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}

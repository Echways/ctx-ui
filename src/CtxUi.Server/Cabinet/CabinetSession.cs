using System.Security.Claims;
using CtxUi.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace CtxUi.Server.Cabinet;

internal sealed record CabinetProvider(string Issuer, string ClientId, string ClientSecret);

internal static class CabinetSession
{
    internal const string Scheme = "CtxUi.Cabinet";
    internal const string ProviderScheme = "CtxUi.Cabinet.Oidc";
    internal const string Policy = "CtxUi.Cabinet.Client";
    internal const string BindingClaim = "ctxui:cabinet:client";
    internal const string CallbackPath = CabinetEndpoints.Prefix + "/callback";

    internal static CabinetProvider? ReadProvider(IConfiguration section)
    {
        var config = section.GetSection("Cabinet");
        if (!config.GetValue<bool>("Enabled"))
            return null;

        var issuer = config["Issuer"];
        var clientId = config["ClientId"];
        var secret = config["ClientSecret"];
        if (config.GetValue<bool>("ExtensionLogin") && issuer is null && clientId is null && secret is null)
            return new CabinetProvider("", "", "");

        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Cabinet requires an HTTPS Issuer, ClientId and ClientSecret.");

        return new CabinetProvider(issuer!, clientId, secret);
    }

    internal static void Register(IServiceCollection services, CabinetProvider provider)
    {
        var access = CabinetAccessFlow.Installed(services);
        if (access)
            CabinetAccessFlow.Register(services, provider);
        else if (provider.Issuer.Length == 0)
            throw new InvalidOperationException("ExtensionLogin requires a cabinet access extension.");

        services.AddAntiforgery();
        services.AddAuthorizationBuilder().AddPolicy(Policy,
            policy => policy.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());

        services.AddAuthentication()
            .AddCookie(Scheme, options =>
            {
                options.Cookie.Name = "__Secure-CtxUi.Cabinet";
                options.Cookie.Path = CabinetEndpoints.Prefix;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.HttpOnly = true;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = async ctx =>
                {
                    if (access ? !await CabinetAccessFlow.IsCurrentAsync(ctx.HttpContext, ctx.Principal, provider)
                        : !string.Equals(ctx.Principal?.FindFirstValue("iss"), provider.Issuer, StringComparison.Ordinal))
                        ctx.RejectPrincipal();
                };
                options.Events.OnRedirectToLogin = ctx =>
                {
                    if (ctx.Request.Headers.Accept.Any(value => value?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true))
                    {
                        var target = ctx.Request.Path + ctx.Request.QueryString;
                        ctx.Response.Redirect(ctx.Request.PathBase + CabinetEndpoints.Prefix + "/login"
                            + QueryString.Create("returnUrl", target));
                    }
                    else
                    {
                        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    }

                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = ctx =>
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });

        if (provider.Issuer.Length == 0)
            return;

        services.AddAuthentication().AddOpenIdConnect(ProviderScheme, options =>
            {
                options.Authority = provider.Issuer;
                options.TokenValidationParameters.ValidIssuer = provider.Issuer;
                options.ClientId = provider.ClientId;
                options.ClientSecret = provider.ClientSecret;
                options.SignInScheme = access ? CabinetAccessFlow.Pending : Scheme;
                options.CallbackPath = CallbackPath;
                options.RemoteSignOutPath = PathString.Empty;
                options.SignedOutCallbackPath = PathString.Empty;
                options.ResponseType = "code";
                options.UsePkce = true;
                options.MapInboundClaims = false;
                options.ClaimActions.Clear();
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Events.OnTokenValidated = ValidateBindingAsync;
                options.Events.OnRemoteFailure = ctx =>
                {
                    ctx.HandleResponse();
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });
    }

    private static async Task ValidateBindingAsync(TokenValidatedContext ctx)
    {
        var subject = ctx.Principal?.FindFirstValue("sub");
        var issuer = ctx.SecurityToken.Issuer;
        if (!string.Equals(issuer, ctx.Options.TokenValidationParameters.ValidIssuer, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(subject))
        {
            ctx.Fail("Invalid cabinet identity.");
            return;
        }

        if (ctx.Options.SignInScheme == CabinetAccessFlow.Pending)
        {
            ctx.Principal = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("iss", issuer), new Claim("sub", subject)], CabinetAccessFlow.Pending));
            return;
        }

        var identity = new CabinetIdentity(issuer, subject);
        if (await ResolveAsync(ctx.HttpContext, identity) is not { } clientId)
        {
            ctx.Fail("The account has no cabinet binding.");
            return;
        }

        ctx.Principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("iss", issuer), new Claim("sub", subject), new Claim(BindingClaim, clientId.ToString("D"))],
            Scheme));
    }

    internal static async Task<Guid?> ResolveAsync(HttpContext http, CabinetIdentity identity)
    {
        var binding = http.RequestServices.GetServices<ICabinetBinding>().SingleOrDefault();
        if (binding is null)
            return null;

        var clientId = await binding.ResolveAsync(identity, http.RequestAborted);
        return clientId == Guid.Empty ? null : clientId;
    }
}

using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.OpenApi;
using CtxUi.Core.ApiKeys;
using CtxUi.Core.Routing;

namespace CtxUi.Server.Api;

public static class ApiServices
{
    public const string Document = "v1";
    public const string Prefix = "/api/v1";
    public const string SwaggerPath = "swagger";

    public const string ExtensionsPolicy = "Extensions";

    private const string Policy = "api";

    private sealed record RequiredPermissions(string[] Values);

    internal static RouteHandlerBuilder Requires(this RouteHandlerBuilder route, params string[] permissions) =>
        route.WithMetadata(new RequiredPermissions(permissions));

    private static bool Allows(HttpContext http, params string[] permissions)
    {
        return http.User.Identities.Any(identity =>
            identity.IsAuthenticated && identity.AuthenticationType == ApiKeyAuthentication.SchemeName &&
            (identity.HasClaim(ApiKeyAuthentication.PermissionClaim, ApiPermissions.Full) ||
             permissions.All(permission => identity.HasClaim(ApiKeyAuthentication.PermissionClaim, permission))));
    }

    public static IServiceCollection AddCtxUiApi(this IServiceCollection services)
    {
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthentication>(ApiKeyAuthentication.SchemeName, null);
        services.AddAuthorizationBuilder()
            .AddPolicy(Policy,
                policy => policy.AddAuthenticationSchemes(ApiKeyAuthentication.SchemeName).RequireAuthenticatedUser()
                    .RequireAssertion(context => context.Resource is HttpContext http &&
                        http.GetEndpoint()?.Metadata.GetMetadata<RequiredPermissions>() is { Values.Length: > 0 } grants &&
                        Allows(http, grants.Values)));
        services.AddAuthorizationBuilder()
            .AddPolicy(ExtensionsPolicy, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.ApplicationScheme, ApiKeyAuthentication.SchemeName)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.Resource is HttpContext http &&
                    (http.Request.Headers.Authorization.Count > 0
                        ? Allows(http, ApiPermissions.Extensions)
                        : context.User.Identities.Any(identity => identity.IsAuthenticated &&
                            identity.AuthenticationType == IdentityConstants.ApplicationScheme))));
        services.AddProblemDetails();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddOpenApi(Document, options =>
        {
            options.ShouldInclude = description =>
                description.RelativePath?.StartsWith("api/", StringComparison.Ordinal) == true;
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "ctx-ui",
                    Version = Document,
                    Description = "Inbounds, clients and call accounting. Issue a key with ctx-ui apikey add <name> " +
                                  "or in the panel and send it as Authorization: Bearer <key>."
                };
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[ApiKeyAuthentication.SchemeName] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    Description = "API key of the form ctxk_…"
                };
                document.Security =
                [
                    new OpenApiSecurityRequirement
                        { [new OpenApiSecuritySchemeReference(ApiKeyAuthentication.SchemeName, document)] = [] }
                ];
                return Task.CompletedTask;
            });
        });
        return services;
    }

    public static IApplicationBuilder UseCtxUiApiDocs(this IApplicationBuilder app)
    {
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments("/api"),
            api => api.UseStatusCodePages());
        return app.UseSwaggerUI(options =>
        {
            options.RoutePrefix = SwaggerPath;
            options.SwaggerEndpoint($"../openapi/{Document}.json", $"ctx-ui {Document}");
            options.DocumentTitle = "ctx-ui API";
        });
    }

    public static WebApplication MapCtxUiApi(this WebApplication app)
    {
        app.MapOpenApi("/openapi/{documentName}.json");
        var api = app.MapGroup(Prefix).RequireAuthorization(Policy).AddEndpointFilter<ApiChanges>();
        api.MapInbounds();
        api.MapClients();
        api.MapGet("/harnesses", (ISnapshotSource snapshots) =>
            {
                var endpoints = snapshots.Current.PublicEndpoints;
                return endpoints.Profiles.Where(profile => profile.Enabled)
                    .Select(profile => new { profile.Id, profile.Name, PublicUrl = endpoints.EffectiveUrl(profile) });
            })
            .Requires(ApiPermissions.InboundsRead)
            .WithTags("harnesses").WithSummary("Enabled harness profiles and their effective public URLs");
        api.MapOAuth();
        api.MapUsage();
        app.Map("/api/{**rest}", () => Results.NotFound()).ExcludeFromDescription();
        return app;
    }
}

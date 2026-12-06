using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using CtxUi.Core.Clients;
using CtxUi.Core.Routing;
using CtxUi.Core.SignIn;

namespace CtxUi.Gateway;

public static class GatewayServices
{
    public static IServiceCollection AddCtxUiGateway(this IServiceCollection services, IConfiguration section)
    {
        services.Configure<GatewayOptions>(section);
        services.AddHttpForwarder();
        services.AddMetrics();
        services.AddSingleton<GatewayMetrics>();
        services.AddHttpContextAccessor();
        services.AddTelemetryConsumer<ResponseTrafficTelemetry>();
        services.AddSingleton<SnapshotStore>();
        services.AddSingleton<IRoutingRefresh>(provider => provider.GetRequiredService<SnapshotStore>());
        services.AddSingleton<ISnapshotSource>(provider => provider.GetRequiredService<SnapshotStore>());
        services.AddSingleton(provider => new CredentialReader(provider.GetService<IAccessTokenValidator>()));
        services.AddSingleton<DeviceTouch>();
        services.AddHostedService<SnapshotRefresher>();
        services.AddSingleton<HttpUpstream>();
        services.AddSingleton<ClientTouch>();
        services.AddSingleton<ClientLimiter>();
        services.AddSingleton<QuotaLedger>();
        services.AddHostedService<QuotaSaver>();
        services.AddSingleton<UsageJournal>();
        services.AddHostedService<UsageWriter>();
        services.AddSingleton<GatewayHandler>();
        return services;
    }

    public const string Path = "/mcp";

    public static WebApplication MapCtxUiGateway(this WebApplication app)
    {
        app.Map(Path + "/{slug}", app.Services.GetRequiredService<GatewayHandler>().HandleAsync);
        app.Map(Path + "/{**rest}", context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
        return app;
    }

    public static async Task LoadCtxUiGatewayAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using (var scope = services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<ClientService>().LoadUsageAsync(ct);
            services.GetRequiredService<QuotaLedger>().Restore(stored);
        }

        await services.GetRequiredService<SnapshotStore>().ReloadAsync(ct);
    }
}

using OpenIddict.Abstractions;
using OpenIddict.Server;
using CtxUi.Core.Routing;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace CtxUi.Connect.Tokens;

public sealed class SubscriptionRefreshLifetime(ISnapshotSource snapshots)
    : IOpenIddictServerHandler<ProcessSignInContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseSingletonHandler<SubscriptionRefreshLifetime>()
            .SetOrder(OpenIddictServerHandlers.PrepareRefreshTokenPrincipal.Descriptor.Order + 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(ProcessSignInContext context)
    {
        if (context.RefreshTokenPrincipal is { } refresh
            && Guid.TryParse(refresh.GetClaim(Claims.Subject), out var clientId)
            && snapshots.Current.ClientById(clientId)?.ExpiresAt is not null)
            refresh.SetExpirationDate(null);

        return ValueTask.CompletedTask;
    }
}

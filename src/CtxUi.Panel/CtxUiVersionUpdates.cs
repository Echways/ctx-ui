using Enfilade;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace CtxUi.Panel;

internal sealed class CtxUiVersionUpdates(
    HttpClient http,
    AuthenticationStateProvider authentication,
    SystemdUpdateRequest requests,
    IJSRuntime js) : IVersionUpdates
{
    private readonly GitHubVersionUpdates _releases = new(http, "Echways/ctx-ui");

    public async Task<VersionUpdate?> CheckAsync(string currentVersion, CancellationToken cancellationToken)
    {
        var release = await _releases.CheckAsync(currentVersion, cancellationToken);
        if (release is not null &&
            (await authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated == true &&
            requests.Available)
            return release with { InstallAsync = InstallAsync };

        return release;
    }

    private async Task InstallAsync(CancellationToken cancellationToken)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>(
            "import", cancellationToken, "./_content/CtxUi.Panel/version-update.js");
        await module.InvokeVoidAsync("requestUpdate", cancellationToken);
    }
}

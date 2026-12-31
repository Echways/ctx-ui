using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace CtxUi.IntegrationTests;

public class PanelVersionUpdateTests
{
    [Fact]
    public async Task The_update_endpoint_requires_a_current_admin_cookie_and_an_antiforgery_token()
    {
        await using var gateway = await GatewayHost.StartAsync();
        var admin = await gateway.AddAdminAsync();
        using var panel = new PanelClient(gateway);
        using var anonymous = await panel.GetAsync("version-update/token");
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);

        using var signedIn = await panel.SignInAsync("root", admin.Password);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        using var missingToken = await panel.PostAsync("version-update/", [], withToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);

        using var token = await panel.GetAsync("version-update/token");
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        using var payload = JsonDocument.Parse(await token.Content.ReadAsStringAsync());
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = payload.RootElement.GetProperty("requestToken").GetString()!,
        };
        using var unavailable = await panel.PostAsync("version-update/", fields, withToken: false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);

        using var signedOut = await panel.SignOutAsync();
        using var expired = await panel.PostAsync("version-update/", fields, withToken: false);
        Assert.Equal(HttpStatusCode.Redirect, expired.StatusCode);
    }

    [Fact]
    public async Task Clicking_the_version_shows_the_ctx_ui_release_without_install_on_an_unmanaged_host()
    {
        await using var gateway = await GatewayHost.StartAsync(builder => builder.Services.AddHttpClient("CtxUiVersionUpdates")
            .ConfigurePrimaryHttpMessageHandler(() => new LatestRelease()));
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;

        await page.Locator("button.version").ClickAsync();

        await Expect(page.GetByRole(AriaRole.Status).Filter(new LocatorFilterOptions { HasText = "Доступна версия 9.0.0." }))
            .ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Что нового" }))
            .ToHaveAttributeAsync("href", "https://github.com/Echways/ctx-ui/releases/tag/v9.0.0");
        await Expect(page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Начать обновление" })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task The_version_dialog_shows_loaded_extension_versions()
    {
        await using var gateway = await SampleExtensionHost.StartAsync(configure: builder =>
            builder.Services.AddHttpClient("CtxUiVersionUpdates").ConfigurePrimaryHttpMessageHandler(() => new LatestRelease()));
        await using var session = await PanelSession.SignInAsync(gateway);

        await session.Page.Locator("button.version").ClickAsync();

        await Expect(session.Page.Locator(".component-versions dt").Last).ToHaveTextAsync("Sample");
        await Expect(session.Page.Locator(".component-versions dd").Last).ToHaveTextAsync("1.2.3");
    }

    private sealed class LatestRelease : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.github.com/repos/Echways/ctx-ui/releases/latest", request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"tag_name":"v9.0.0"}"""),
            });
        }
    }
}

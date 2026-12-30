using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using CtxUi.Core.SignIn;
using CtxUi.Core.Usage;
using CtxUi.Extensions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace CtxUi.IntegrationTests;

public class CabinetTests
{
    [Fact]
    public async Task Verified_provider_identity_requires_extension_approval_and_a_live_stamp()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(1));
        await using var provider = await FakeOidcProvider.StartAsync(certificate);
        var binding = new Binding();
        var stamp = Guid.NewGuid();
        const string access = "CtxUi.Cabinet.Access.v1";
        await using var gateway = await SampleExtensionHost.StartAsync(configure: builder =>
        {
            builder.WebHost.ConfigureKestrel(options =>
                options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
            builder.Configuration["CtxUi:Cabinet:Enabled"] = "true";
            builder.Configuration["CtxUi:Cabinet:Issuer"] = provider.Issuer;
            builder.Configuration["CtxUi:Cabinet:ClientId"] = "cabinet-test";
            builder.Configuration["CtxUi:Cabinet:ClientSecret"] = "test-secret";
            builder.Services.AddSingleton<ICabinetBinding>(binding);
            builder.Services.AddKeyedSingleton<Func<CabinetIdentity, CancellationToken, Task<Guid?>>>(access,
                (_, _) => Task.FromResult<Guid?>(stamp));
            builder.Services.AddKeyedSingleton<Func<HttpContext, CabinetIdentity?, IReadOnlyDictionary<string, string>,
                Task<(CabinetIdentity?, Guid?, IResult)>>>(access, (_, identity, _) =>
                Task.FromResult((identity, (Guid?)stamp, Results.Ok())));
            builder.Services.PostConfigure<OpenIdConnectOptions>("oidc",
                options => options.BackchannelHttpHandler = Handler(certificate));
            builder.Services.PostConfigure<OpenIdConnectOptions>("CtxUi.Cabinet.Oidc",
                options => options.BackchannelHttpHandler = Handler(certificate));
        });
        await using var upstream = await FakeUpstream.StartAsync();
        await gateway.AddInboundAsync("echo", upstream.McpUrl);
        var template = await gateway.AddClientAsync("Template", ["echo"], limits: new(42, 3, 500));
        var id = await gateway.ChangeAsync(services =>
            services.GetRequiredKeyedService<Func<Guid, string, CancellationToken, Task<Guid?>>>(access)
                (template.Client.Id, "New user", CancellationToken.None));
        Assert.NotNull(id);
        Assert.NotEqual(template.Client.Id, id);
        provider.Subject = "new";
        binding.Accounts[new(provider.Issuer, "new")] = id.Value;
        using var browser = new HttpClient(Handler(certificate)) { BaseAddress = new Uri(gateway.BaseUrl) };
        await ExpectStatus(browser.PostAsync("/cabinet/access", null), HttpStatusCode.BadRequest);
        await ExpectStatus(browser.PostAsJsonAsync("/cabinet/access", new { action = "restart" }), HttpStatusCode.BadRequest);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["action"] = "restart" });
        await ExpectStatus(browser.PostAsync("/cabinet/access", form), HttpStatusCode.BadRequest);
        using var challenge = await browser.GetAsync("/cabinet/access/provider/cabinet");
        using var authorize = await browser.GetAsync(challenge.Headers.Location);
        using var callback = await browser.GetAsync(authorize.Headers.Location);
        Assert.Equal("/cabinet/access", callback.Headers.Location?.OriginalString);
        await ExpectStatus(browser.GetAsync("/cabinet/profile"), HttpStatusCode.Unauthorized);
        await ExpectStatus(browser.GetAsync("/cabinet/access"), HttpStatusCode.OK);
        var profile = await browser.GetFromJsonAsync<CabinetProfile>("/cabinet/profile");
        Assert.Equal(id, profile!.Id);
        Assert.Equal(500, profile.QuotaCalls);
        stamp = Guid.NewGuid();
        await ExpectStatus(browser.GetAsync("/cabinet/profile"), HttpStatusCode.Unauthorized);

        await gateway.ArrangeAsync(async services =>
        {
            var settings = services.GetRequiredService<SignInSettingsService>();
            await settings.SetProviderAsync(new ProviderSetup("oidc", "connected", "secret", provider.Issuer, "Work"));
            await settings.UpdateAsync(new SignInSettingsUpdate { Enabled = true }, gateway.Issuer);
        });
        binding.Accounts[new($"urn:ctx-ui:provider:oidc:{Uri.EscapeDataString(provider.Issuer)}:connected", "new")] = id.Value;
        using var connected = await browser.GetAsync("/cabinet/access/provider/oidc");
        Assert.Equal(HttpStatusCode.Redirect, connected.StatusCode);
        using var consent = await browser.GetAsync(connected.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, consent.StatusCode);
        using var finish = await browser.GetAsync(consent.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, finish.StatusCode);
        Assert.Equal("/connect/cabinet-complete", finish.Headers.Location?.OriginalString);
        using var handoff = await browser.GetAsync(finish.Headers.Location);
        Assert.Equal("/cabinet/access", handoff.Headers.Location?.OriginalString);
        await ExpectStatus(browser.GetAsync("/cabinet/access"), HttpStatusCode.OK);
        await ExpectStatus(browser.GetAsync("/cabinet/profile"), HttpStatusCode.OK);
        await gateway.ArrangeAsync(services => services.GetRequiredService<SignInSettingsService>()
            .UpdateAsync(new SignInSettingsUpdate { Enabled = false }, gateway.Issuer));
        await ExpectStatus(browser.GetAsync("/cabinet/profile"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cabinet_is_scoped_to_the_live_binding_and_keeps_operator_access_separate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(1));
        await using var provider = await FakeOidcProvider.StartAsync(certificate);
        var binding = new Binding();
        await using var gateway = await SampleExtensionHost.StartAsync(configure: builder =>
        {
            builder.WebHost.ConfigureKestrel(options =>
                options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
            builder.Configuration["CtxUi:Cabinet:Enabled"] = "true";
            builder.Configuration["CtxUi:Cabinet:Issuer"] = provider.Issuer;
            builder.Configuration["CtxUi:Cabinet:ClientId"] = "cabinet-test";
            builder.Configuration["CtxUi:Cabinet:ClientSecret"] = "test-secret";
            builder.Services.AddSingleton<ICabinetBinding>(binding);
            builder.Services.PostConfigure<OpenIdConnectOptions>("CtxUi.Cabinet.Oidc",
                options => options.BackchannelHttpHandler = Handler(certificate));
        });
        await using var upstream = await FakeUpstream.StartAsync();
        var inbound = await gateway.AddInboundAsync("echo", upstream.McpUrl);
        var first = await gateway.AddClientAsync("First account", ["echo"]);
        var second = await gateway.AddClientAsync("Second account", ["echo"]);
        var admin = await gateway.AddAdminAsync();
        binding.Accounts[new(provider.Issuer, "first")] = first.Client.Id;
        binding.Accounts[new(provider.Issuer, "second")] = second.Client.Id;

        var cabinetCookies = new CookieContainer();
        using var browserA = new HttpClient(Handler(certificate, cabinetCookies)) { BaseAddress = new Uri(gateway.BaseUrl) };
        using var browserB = new HttpClient(Handler(certificate)) { BaseAddress = new Uri(gateway.BaseUrl) };
        const string page = "/cabinet/extensions/sample/";
        await ExpectStatus(browserA.GetAsync(page), HttpStatusCode.Unauthorized);
        provider.Subject = "first";
        await LoginAsync(browserA, provider, page);
        provider.Subject = "second";
        await LoginAsync(browserB, provider, page);

        using var opened = await browserA.GetAsync(page);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.True(opened.Headers.CacheControl?.NoStore);
        Assert.Contains(first.Client.Name, await opened.Content.ReadAsStringAsync());
        var profile = await browserA.GetFromJsonAsync<CabinetProfile>($"/cabinet/profile?id={second.Client.Id}");
        Assert.Equal(first.Client.Id, profile!.Id);
        Assert.Equal(second.Client.Id, (await browserB.GetFromJsonAsync<CabinetProfile>("/cabinet/profile"))!.Id);
        await ExpectStatus(browserA.GetAsync($"/cabinet/profile/{second.Client.Id}"), HttpStatusCode.NotFound);

        await gateway.ArrangeAsync(async services =>
        {
            var now = DateTimeOffset.UtcNow;
            await services.GetRequiredService<UsageStore>().AppendAsync(
            [
                new(first.Client.Id, inbound.Id, now, "tools/call", "lookup", 12, UsageOutcome.ToolSucceeded),
                new(second.Client.Id, inbound.Id, now, "tools/call", "private", 15, UsageOutcome.ToolError)
            ]);
            var devices = services.GetRequiredService<DeviceService>();
            await devices.AdmitAsync(first.Client.Id, "first", new("Laptop", "192.0.2.1", "key"));
            await devices.AdmitAsync(second.Client.Id, "second", new("Phone", "192.0.2.2", "key"));
        });
        using var response = await browserA.GetAsync($"/cabinet/activity?clientId={second.Client.Id}");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var activity = await response.Content.ReadFromJsonAsync<JsonElement>();
        var requestRow = Assert.Single(activity.GetProperty("requests").EnumerateArray());
        Assert.Equal("lookup", requestRow.GetProperty("tool").GetString());
        Assert.Equal("ToolSucceeded", requestRow.GetProperty("outcome").GetString());
        Assert.False(requestRow.TryGetProperty("clientId", out _));
        Assert.False(requestRow.TryGetProperty("inboundId", out _));
        var device = Assert.Single(activity.GetProperty("devices").EnumerateArray());
        Assert.Equal("Laptop", device.GetProperty("name").GetString());
        Assert.False(device.TryGetProperty("signInIp", out _));
        Assert.False(device.TryGetProperty("id", out _));
        var day = Assert.Single(activity.GetProperty("days").EnumerateArray());
        Assert.Equal(1, day.GetProperty("calls").GetInt32());

        var panel = "/" + gateway.PanelPath;
        var ticket = Assert.Single(cabinetCookies.GetCookies(new Uri(gateway.BaseUrl + page)).Cast<System.Net.Cookie>(),
            cookie => cookie.Name == "__Secure-CtxUi.Cabinet");
        await ExpectStatus(WithTicketAsync(browserA, panel + "/", ticket), HttpStatusCode.Redirect);
        await ExpectStatus(WithTicketAsync(browserA, panel + "/extensions/sample/ping", ticket),
            HttpStatusCode.Unauthorized);
        await ExpectStatus(browserA.GetAsync(panel + page), HttpStatusCode.NotFound);
        await ExpectStatus(browserA.GetAsync("/k/unused" + page), HttpStatusCode.NotFound);

        var operatorCookies = new CookieContainer();
        using var operatorBrowser = new HttpClient(Handler(certificate, operatorCookies))
        { BaseAddress = new Uri(gateway.BaseUrl) };
        using var form = await operatorBrowser.GetAsync(panel + "/login");
        var html = await form.Content.ReadAsStringAsync();
        var token = System.Text.RegularExpressions.Regex.Match(html,
            "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        await ExpectStatus(operatorBrowser.PostAsync(panel + "/login", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["_handler"] = "login",
                ["Input.Name"] = "root",
                ["Input.Password"] = admin.Password,
                ["__RequestVerificationToken"] = token
            })), HttpStatusCode.Redirect);
        await ExpectStatus(operatorBrowser.GetAsync("/cabinet/activity"), HttpStatusCode.Unauthorized);
        await ExpectStatus(operatorBrowser.GetAsync(page), HttpStatusCode.Unauthorized);
        await ExpectStatus(operatorBrowser.GetAsync(panel + "/extensions/sample/ping"), HttpStatusCode.OK);

        var browser = await PanelSession.SharedBrowserAsync();
        await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = gateway.BaseUrl,
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 390, Height = 844 }
        });
        await context.AddCookiesAsync([new Microsoft.Playwright.Cookie
        {
            Name = ticket.Name, Value = ticket.Value, Domain = ticket.Domain, Path = ticket.Path,
            Secure = true, HttpOnly = true
        }]);
        var tab = await context.NewPageAsync();
        Assert.Equal(200, (await tab.GotoAsync(page))!.Status);
        await Assertions.Expect(tab.GetByRole(AriaRole.Heading, new() { Name = first.Client.Name }))
            .ToBeVisibleAsync();
        var action = tab.GetByRole(AriaRole.Button, new() { Name = "Check access" });
        await action.ClickAsync();
        await Assertions.Expect(tab.Locator("#access-result")).ToHaveTextAsync("200");
        Assert.True(binding.Accounts.TryRemove(new(provider.Issuer, "first"), out _));
        await action.ClickAsync();
        await Assertions.Expect(tab.Locator("#access-result")).ToHaveTextAsync("403");
        await ExpectStatus(browserA.GetAsync(page), HttpStatusCode.Forbidden);
        await ExpectStatus(browserA.GetAsync("/cabinet/activity"), HttpStatusCode.Forbidden);
        await ExpectStatus(browserB.GetAsync(page), HttpStatusCode.OK);
        await ExpectStatus(operatorBrowser.GetAsync(panel + "/"), HttpStatusCode.OK);

        var csrf = await browserA.GetFromJsonAsync<CsrfToken>("/cabinet/antiforgery");
        await ExpectStatus(browserA.PostAsync("/cabinet/logout", null), HttpStatusCode.BadRequest);
        await ExpectStatus(PostAsync(browserA, "/cabinet/logout", csrf!), HttpStatusCode.NoContent);
        await ExpectStatus(browserA.GetAsync(page), HttpStatusCode.Unauthorized);

        const string formLogout = "/cabinet/logout?confirm=true";
        await ExpectStatus(browserB.PostAsync(formLogout, null), HttpStatusCode.BadRequest);
        var formToken = await browserB.GetFromJsonAsync<CsrfToken>("/cabinet/antiforgery");
        using var confirmation = await browserB.PostAsync(formLogout, new FormUrlEncodedContent(
            new Dictionary<string, string> { [formToken!.FormFieldName] = formToken.RequestToken }));
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        Assert.True(confirmation.Headers.CacheControl?.NoStore);
        Assert.Equal("text/html", confirmation.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<h1>Signed out</h1>", await confirmation.Content.ReadAsStringAsync());
        await ExpectStatus(browserB.GetAsync(page), HttpStatusCode.Unauthorized);
    }

    private static HttpClientHandler Handler(X509Certificate2 certificate, CookieContainer? cookies = null) => new()
    {
        AllowAutoRedirect = false,
        CookieContainer = cookies ?? new CookieContainer(),
        ServerCertificateCustomValidationCallback = (_, peer, _, _) => peer?.Thumbprint == certificate.Thumbprint
    };

    private static async Task LoginAsync(HttpClient browser, FakeOidcProvider provider, string target)
    {
        using var challenge = await browser.GetAsync(QueryHelpers.AddQueryString("/cabinet/login", "returnUrl", target));
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.Equal(provider.Issuer + "/authorize", challenge.Headers.Location!.GetLeftPart(UriPartial.Path));
        using var authorize = await browser.GetAsync(challenge.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        using var callback = await browser.GetAsync(authorize.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(target, callback.Headers.Location!.OriginalString);
    }

    private static async Task<HttpResponseMessage> WithTicketAsync(HttpClient client, string path, System.Net.Cookie ticket)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{ticket.Name}={ticket.Value}");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, CsrfToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add(token.HeaderName, token.RequestToken);
        return await client.SendAsync(request);
    }

    private static async Task ExpectStatus(Task<HttpResponseMessage> request, HttpStatusCode status)
    {
        using var response = await request;
        Assert.Equal(status, response.StatusCode);
    }

    private sealed record CsrfToken(string HeaderName, string FormFieldName, string RequestToken);

    private sealed class Binding : ICabinetBinding
    {
        public ConcurrentDictionary<CabinetIdentity, Guid> Accounts { get; } = new();

        public Task<Guid?> ResolveAsync(CabinetIdentity identity, CancellationToken cancellationToken) =>
            Task.FromResult(Accounts.TryGetValue(identity, out var id) ? (Guid?)id : null);
    }
}

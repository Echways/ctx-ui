using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using CtxUi.Core.Clients;
using CtxUi.Core.Settings;
using static Microsoft.Playwright.Assertions;

namespace CtxUi.IntegrationTests;

public class PanelConnectionTests
{
    private const string PublicUrl = "https://mcp.example.org:9443";

    private static Task<GatewayHost> StartAsync()
    {
        return GatewayHost.StartAsync(builder =>
        {
            builder.Configuration["CtxUi:RefreshInterval"] = "01:00:00";
            builder.Configuration["CtxUi:PublicUrl"] = PublicUrl + "/";
        });
    }

    private static async Task<IPage> OpenClientsAsync(PanelSession session)
    {
        await session.Page.GetByRole(AriaRole.Navigation)
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Клиенты" }).ClickAsync();
        await Expect(session.Page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Клиенты" }))
            .ToBeVisibleAsync();
        return session.Page;
    }

    private static ILocator Row(IPage page, string name)
    {
        return page.GetByRole(AriaRole.Row).Filter(new LocatorFilterOptions { HasText = name });
    }

    private static ILocator Dialog(IPage page)
    {
        return page.GetByRole(AriaRole.Dialog);
    }

    private static ILocator Token(IPage page)
    {
        return Dialog(page).GetByLabel("Токен", new LocatorGetByLabelOptions { Exact = true });
    }

    private static ILocator Address(IPage page, string slug, string kind)
    {
        return Dialog(page).GetByRole(AriaRole.Region, new LocatorGetByRoleOptions { Name = slug, Exact = true })
            .GetByLabel(kind, new LocatorGetByLabelOptions { Exact = true });
    }

    private static ILocator Message(IPage page)
    {
        return Dialog(page).GetByLabel("Сообщение для клиента", new LocatorGetByLabelOptions { Exact = true });
    }

    private static Task<string> ClipboardAsync(IPage page)
    {
        return page.EvaluateAsync<string>("navigator.clipboard.readText()");
    }

    [Fact]
    public async Task Public_URL_settings_update_the_harness_selector_and_all_connection_details()
    {
        await using var gateway = await StartAsync();
        await gateway.AddInboundAsync("learn", "https://learn.example.org/mcp");
        await gateway.AddInboundAsync("docs", "https://docs.example.org/mcp");
        var issued = await gateway.AddClientAsync("Иванов", ["learn", "docs"]);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GetByRole(AriaRole.Navigation)
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Публичные адреса" }).ClickAsync();

        var global = page.GetByRole(AriaRole.Region, new() { Name = "Глобальный публичный адрес" });
        var globalUrl = global.GetByRole(AriaRole.Textbox, new() { Name = "Глобальный публичный адрес" });
        var save = global.GetByRole(AriaRole.Button, new() { Name = "Сохранить" });
        await globalUrl.FillAsync("http://ctx.example.org");
        await save.ClickAsync();
        await Expect(page.GetByText("Введите HTTPS-адрес", new PageGetByTextOptions { Exact = false })).ToBeVisibleAsync();
        const string changed = "https://ctx.example.org:9443";
        await globalUrl.FillAsync(changed + "/");
        await save.ClickAsync();
        await Expect(global.Locator("output").First).ToHaveTextAsync(changed);

        var harness = page.Locator("section").Filter(new LocatorFilterOptions
        {
            Has = page.GetByRole(AriaRole.Heading, new() { Name = "ChatGPT Web", Exact = true })
        }).Last;
        await harness.GetByRole(AriaRole.Button, new() { Name = "Изменить" }).ClickAsync();
        const string tunnel = "https://tunnel.example.org";
        await harness.GetByRole(AriaRole.Textbox, new() { Name = "Собственный публичный адрес" }).FillAsync(tunnel);
        await harness.GetByRole(AriaRole.Button, new() { Name = "Сохранить" }).ClickAsync();
        await Expect(harness.Locator("output")).ToHaveTextAsync(tunnel);

        await OpenClientsAsync(session);
        await Row(page, "Иванов").GetByRole(AriaRole.Button, new() { Name = "Подключение" }).ClickAsync();
        await Expect(Address(page, "learn", "С заголовком")).ToHaveTextAsync(changed + "/mcp/learn");

        await Dialog(page).GetByRole(AriaRole.Combobox, new() { Name = "Профиль подключения" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = "ChatGPT Web", Exact = true }).ClickAsync();

        await Expect(Address(page, "learn", "С заголовком")).ToHaveTextAsync(tunnel + "/mcp/learn");
        await Expect(Address(page, "docs", "С токеном в пути"))
            .ToHaveTextAsync($"{tunnel}/k/{issued.Token}/mcp/docs");
        await Expect(Message(page)).ToContainTextAsync(tunnel + "/mcp/docs");
        await Expect(Message(page)).Not.ToContainTextAsync(changed);
    }

    [Fact]
    public async Task Public_URL_profiles_can_be_found_by_name_identifier_and_address_with_combined_filters()
    {
        await using var gateway = await StartAsync();
        await gateway.ArrangeAsync(services => services.GetRequiredService<PublicEndpointSettings>()
            .SaveProfileAsync(new HarnessProfile("chatgpt-web", "ChatGPT Web", false, "https://tunnel.example.org")));
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GetByRole(AriaRole.Navigation)
            .GetByRole(AriaRole.Link, new() { Name = "Публичные адреса" }).ClickAsync();

        var profiles = page.GetByRole(AriaRole.Region, new() { Name = "Профили подключения" });
        var search = profiles.GetByRole(AriaRole.Searchbox);
        var chatGpt = profiles.GetByRole(AriaRole.Heading, new() { Name = "ChatGPT Web" });
        var claude = profiles.GetByRole(AriaRole.Heading, new() { Name = "Claude" });
        foreach (var query in new[] { "chatgpt web", "chatgpt-web", " TUNNEL.EXAMPLE.ORG " })
        {
            await search.FillAsync(query);
            await Expect(chatGpt).ToBeVisibleAsync();
            await Expect(claude).ToHaveCountAsync(0);
        }

        await search.FillAsync("");
        await Expect(claude).ToBeVisibleAsync();
        await profiles.GetByRole(AriaRole.Combobox, new() { Name = "Источник адреса" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = "Собственный адрес", Exact = true }).ClickAsync();
        await Expect(claude).ToHaveCountAsync(0);
        await profiles.GetByRole(AriaRole.Combobox, new() { Name = "Состояние" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = "Включён", Exact = true }).ClickAsync();
        await Expect(profiles.GetByText("Профили не найдены")).ToBeVisibleAsync();

        await profiles.GetByRole(AriaRole.Combobox, new() { Name = "Состояние" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = "Отключён", Exact = true }).ClickAsync();
        await Expect(chatGpt).ToBeVisibleAsync();
        await Expect(claude).ToHaveCountAsync(0);

        var profile = profiles.GetByRole(AriaRole.Region, new() { Name = "ChatGPT Web" });
        await profile.GetByRole(AriaRole.Button, new() { Name = "Изменить" }).ClickAsync();
        var name = profile.GetByRole(AriaRole.Textbox, new() { Name = "Имя", Exact = true });
        await name.FillAsync("Черновик");
        await search.FillAsync("Cursor");
        await Expect(name).ToHaveValueAsync("Черновик");
        await profile.GetByRole(AriaRole.Button, new() { Name = "Отмена" }).ClickAsync();
        await Expect(profiles.GetByText("Профили не найдены")).ToBeVisibleAsync();

        await search.FillAsync("chatgpt");
        await profiles.GetByRole(AriaRole.Button, new() { Name = "Сбросить фильтры" }).ClickAsync();
        await Expect(search).ToHaveValueAsync("");
        await Expect(chatGpt).ToBeVisibleAsync();
        await Expect(claude).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Public_URL_profile_editor_fits_a_narrow_screen_with_a_long_address()
    {
        await using var gateway = await StartAsync();
        var url = $"https://{new string('a', 63)}.example.org";
        await gateway.ArrangeAsync(services => services.GetRequiredService<PublicEndpointSettings>()
            .SaveProfileAsync(new HarnessProfile("chatgpt-web", "ChatGPT Web", true, url)));
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GetByRole(AriaRole.Navigation)
            .GetByRole(AriaRole.Link, new() { Name = "Публичные адреса" }).ClickAsync();
        await page.SetViewportSizeAsync(390, 844);
        var profiles = page.GetByRole(AriaRole.Region, new() { Name = "Профили подключения" });
        var profile = profiles.GetByRole(AriaRole.Region, new() { Name = "ChatGPT Web" });
        await profile.GetByRole(AriaRole.Button, new() { Name = "Изменить" }).ClickAsync();
        await profile.ScrollIntoViewIfNeededAsync();

        await Expect(profile.Locator("output")).ToHaveTextAsync(url);
        await Expect(profile.GetByRole(AriaRole.Textbox, new() { Name = "Собственный публичный адрес" })).ToHaveValueAsync(url);
        await Expect(profile.GetByRole(AriaRole.Button, new() { Name = "Сохранить" })).ToBeInViewportAsync();
        Assert.True(await profiles.EvaluateAsync<bool>("section => section.scrollWidth <= section.clientWidth"));

        await profile.GetByRole(AriaRole.Button, new() { Name = "Восстановить глобальный адрес" }).ClickAsync();
        await Expect(profile.Locator("output")).ToHaveTextAsync(PublicUrl);
    }

    [Fact]
    public async Task Dialog_shows_the_token_both_addresses_of_every_inbound_and_a_message_to_send()
    {
        await using var gateway = await StartAsync();
        await gateway.AddInboundAsync("learn", "https://learn.example.org/mcp");
        await gateway.AddInboundAsync("docs", "https://docs.example.org/mcp");
        var issued = await gateway.AddClientAsync("Иванов 4419", ["learn", "docs"]);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenClientsAsync(session);

        await Row(page, "Иванов 4419").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Подключение" })
            .ClickAsync();

        await Expect(Dialog(page)).ToContainTextAsync("Подключение: Иванов 4419");
        await Expect(Token(page)).ToHaveTextAsync(issued.Token);
        await Expect(Address(page, "learn", "С заголовком")).ToHaveTextAsync($"{PublicUrl}/mcp/learn");
        await Expect(Address(page, "learn", "С токеном в пути"))
            .ToHaveTextAsync($"{PublicUrl}/k/{issued.Token}/mcp/learn");
        await Expect(Address(page, "docs", "С заголовком")).ToHaveTextAsync($"{PublicUrl}/mcp/docs");
        Assert.Equal(ConnectionTextOf(issued.Client.Name, issued.Token), await Message(page).TextContentAsync());

        await Dialog(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Закрыть" }).ClickAsync();
        await Expect(Dialog(page)).ToHaveCountAsync(0);
    }

    private static string ConnectionTextOf(string name, string token)
    {
        return $"""
                Доступ к MCP-серверам для «{name}».

                Токен: {token}

                docs
                  адрес: {PublicUrl}/mcp/docs
                  заголовок: Authorization: Bearer {token}
                  если заголовок задать нельзя, адрес с токеном внутри:
                  {PublicUrl}/k/{token}/mcp/docs

                learn
                  адрес: {PublicUrl}/mcp/learn
                  заголовок: Authorization: Bearer {token}
                  если заголовок задать нельзя, адрес с токеном внутри:
                  {PublicUrl}/k/{token}/mcp/learn

                Доступ бессрочный.
                Токен и адрес с токеном равносильны паролю: не передавайте их дальше.
                """.ReplaceLineEndings("\n");
    }

    [Fact]
    public async Task Copy_buttons_put_the_token_an_address_and_the_message_on_the_clipboard()
    {
        await using var gateway = await StartAsync();
        await gateway.AddInboundAsync("learn", "https://learn.example.org/mcp");
        var issued = await gateway.AddClientAsync("Иванов", ["learn"]);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenClientsAsync(session);
        await Row(page, "Иванов").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Подключение" })
            .ClickAsync();

        var copyToken = Dialog(page).GetByRole(AriaRole.Button,
            new LocatorGetByRoleOptions { Name = "Скопировать токен" });
        await copyToken.ClickAsync();
        await Expect(copyToken.GetByText("Скопировано", new() { Exact = true })).ToHaveCSSAsync("opacity", "1");
        var token = await ClipboardAsync(page);
        await Dialog(page)
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Скопировать адрес learn с токеном" })
            .ClickAsync();
        await Eventually.TrueAsync(async () => await ClipboardAsync(page) != token, "адрес попал в буфер обмена");
        var address = await ClipboardAsync(page);
        await Dialog(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Скопировать сообщение" })
            .ClickAsync();
        await Eventually.TrueAsync(async () => await ClipboardAsync(page) != address,
            "сообщение попало в буфер обмена");
        var message = await ClipboardAsync(page);

        Assert.Equal(issued.Token, token);
        Assert.Equal($"{PublicUrl}/k/{issued.Token}/mcp/learn", address);
        Assert.StartsWith("Доступ к MCP-серверам для «Иванов».", message);
    }

    [Fact]
    public async Task Address_with_the_token_taken_from_the_dialog_is_accepted_by_the_gateway()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var gateway = await StartAsync();
        await gateway.AddInboundAsync("learn", upstream.McpUrl);
        await gateway.AddClientAsync("Иванов", ["learn"]);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenClientsAsync(session);
        await Row(page, "Иванов").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Подключение" })
            .ClickAsync();

        var shown = (await Address(page, "learn", "С токеном в пути").TextContentAsync())!;
        using var response = await gateway.Http.SendAsync(GatewayHost.Post(shown[PublicUrl.Length..]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task New_token_is_issued_only_after_confirmation_and_the_old_one_stops_at_once()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var gateway = await StartAsync();
        await gateway.AddInboundAsync("learn", upstream.McpUrl);
        var issued = await gateway.AddClientAsync("Иванов", ["learn"]);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenClientsAsync(session);

        await RowMenu.ChooseAsync(Row(page, "Иванов"), "Новый токен");
        await Expect(Dialog(page)).ToContainTextAsync("Прежний токен сразу перестанет работать");
        await Dialog(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Отмена" }).ClickAsync();
        using var kept = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/learn", issued.Token));

        await RowMenu.ChooseAsync(Row(page, "Иванов"), "Новый токен");
        await Dialog(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Выпустить" }).ClickAsync();
        await Expect(Dialog(page)).ToContainTextAsync("Подключение: Иванов");
        var fresh = (await Token(page).TextContentAsync())!;
        using var old = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/learn", issued.Token));
        using var renewed = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/learn", fresh));

        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.True(AccessToken.IsWellFormed(fresh));
        Assert.NotEqual(issued.Token, fresh);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
    }

    [Fact]
    public async Task Token_whose_saved_copy_cannot_be_opened_is_explained_instead_of_shown()
    {
        await using var gateway = await StartAsync();
        await gateway.AddInboundAsync("learn", "https://learn.example.org/mcp");
        var issued = await gateway.AddClientAsync("Иванов", ["learn"]);
        Directory.Delete(Path.Combine(gateway.DataDir, "keys"), true);
        await gateway.RestartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenClientsAsync(session);

        await Row(page, "Иванов").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Подключение" })
            .ClickAsync();

        await Expect(Dialog(page).GetByRole(AriaRole.Alert)).ToContainTextAsync("Токен показать нельзя");
        await Expect(Token(page)).ToHaveCountAsync(0);
        await Expect(Dialog(page)
                .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Выпустить новый токен" }))
            .ToBeVisibleAsync();
        Assert.DoesNotContain(issued.Token, await page.ContentAsync());
    }

    [Fact]
    public async Task Invite_link_appears_when_oauth_is_on()
    {
        await using var gateway = await StartAsync();
        await gateway.AddInboundAsync("learn", "https://learn.example.org/mcp");
        await gateway.AddClientAsync("Иванов", ["learn"]);
        await OAuthPages.EnableAsync(gateway, PublicUrl);
        await OAuthPages.AddProviderAsync(gateway);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenClientsAsync(session);

        await Row(page, "Иванов").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Подключение" })
            .ClickAsync();
        await Expect(Dialog(page).GetByLabel("Для приложений с входом через браузер"))
            .ToHaveTextAsync($"{PublicUrl}/mcp/learn");
        var invite = Dialog(page).GetByRole(AriaRole.Button, new() { Name = "Ссылка-приглашение", Exact = true });
        await invite.FocusAsync();
        await invite.PressAsync("Enter");

        await Expect(invite).ToHaveAttributeAsync("aria-disabled", "true");
        await Expect(invite).ToBeFocusedAsync();
        await Expect(Dialog(page).GetByLabel("Ссылка-приглашение", new LocatorGetByLabelOptions { Exact = true }))
            .ToContainTextAsync($"{PublicUrl}/connect/invite/");
        await Expect(Message(page)).ToContainTextAsync($"{PublicUrl}/connect/invite/");
    }
}

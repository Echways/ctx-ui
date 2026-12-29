using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Playwright;
using static CtxUi.IntegrationTests.InboundPages;
using static Microsoft.Playwright.Assertions;

namespace CtxUi.IntegrationTests;

public class PanelInboundsTests
{
    [Fact]
    public async Task Empty_list_says_what_an_inbound_is()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);

        var page = await OpenInboundsAsync(session);

        await Expect(page).ToHaveTitleAsync("Inbound'ы · ctx-ui");
        await Expect(page.GetByText("Inbound'ов пока нет")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Table)).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Switch_requires_confirmation_to_disable_an_inbound_with_clients()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var gateway = await StartWithoutPollingAsync();
        var inbound = await gateway.AddInboundAsync("echo", upstream.McpUrl);
        var issued = await gateway.AddClientAsync("Иванов", ["echo"]);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenInboundsAsync(session);

        var toggle = Row(page, "echo").GetByRole(AriaRole.Switch);
        await toggle.UncheckAsync();
        await Expect(Dialog(page)).ToContainTextAsync("для 1 привязанного клиента");
        await Expect(Dialog(page).GetByRole(AriaRole.Link)).ToHaveAttributeAsync(
            "href", $"clients?inbound={inbound.Id}");
        await Dialog(page).GetByRole(AriaRole.Button, new() { Name = "Отмена" }).ClickAsync();
        await Expect(toggle).ToBeCheckedAsync();
        using var kept = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/echo", issued.Token));
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);

        await toggle.UncheckAsync();
        await Dialog(page).GetByRole(AriaRole.Button, new() { Name = "Выключить inbound" }).ClickAsync();
        await Expect(page.GetByText("Inbound «echo» выключен")).ToBeVisibleAsync();
        using var closed = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/echo", issued.Token));

        await Row(page, "echo").GetByRole(AriaRole.Switch).CheckAsync();
        await Expect(page.GetByText("Inbound «echo» включён")).ToBeVisibleAsync();
        using var open = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/echo", issued.Token));

        Assert.Equal(HttpStatusCode.NotFound, closed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
    }

    [Fact]
    public async Task Client_count_opens_a_list_that_can_be_narrowed_to_expired_clients()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var gateway = await GatewayHost.StartAsync(builder => builder.Services.AddSingleton<TimeProvider>(clock));
        var echo = await gateway.AddInboundAsync("echo", "https://echo.example.org/mcp");
        await gateway.AddInboundAsync("docs", "https://docs.example.org/mcp");
        await gateway.AddClientAsync("Иванов", ["echo"]);
        var expiry = clock.GetUtcNow().AddMinutes(1);
        await gateway.AddClientAsync("Петров", ["echo"], expiresAt: expiry);
        await gateway.AddClientAsync("Сидоров", ["docs"], expiresAt: expiry);
        clock.Advance(TimeSpan.FromMinutes(2));
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenInboundsAsync(session);

        await Row(page, "echo").GetByRole(AriaRole.Link, new() { Name = "2", Exact = true }).ClickAsync();
        var rows = page.GetByRole(AriaRole.Row);
        await Expect(rows.Filter(new() { HasText = "Иванов" })).ToBeVisibleAsync();
        await Expect(rows.Filter(new() { HasText = "Петров" })).ToBeVisibleAsync();
        await Expect(rows.Filter(new() { HasText = "Сидоров" })).ToHaveCountAsync(0);

        await page.GetByRole(AriaRole.Combobox, new() { Name = "Состояние", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = "истёк", Exact = true }).ClickAsync();
        await Expect(rows.Filter(new() { HasText = "Петров" })).ToBeVisibleAsync();
        await Expect(rows.Filter(new() { HasText = "Иванов" })).ToHaveCountAsync(0);
        Assert.Contains($"inbound={echo.Id}", page.Url);
        Assert.Contains("state=Expired", page.Url);

        await page.ReloadAsync();
        await Expect(rows.Filter(new() { HasText = "Петров" })).ToBeVisibleAsync();
        await Expect(rows.Filter(new() { HasText = "Сидоров" })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Inbound_is_removed_only_after_the_admin_confirms()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var gateway = await StartWithoutPollingAsync();
        await gateway.AddInboundAsync("echo", upstream.McpUrl);
        await gateway.AddInboundAsync("docs", upstream.McpUrl);
        var issued = await gateway.AddClientAsync("Иванов", ["echo", "docs"]);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenInboundsAsync(session);

        await RowMenu.ChooseAsync(Row(page, "echo"), "Удалить");
        await Expect(Dialog(page)).ToContainTextAsync("Клиентов с доступом к нему: 1");
        await Dialog(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Отмена" }).ClickAsync();
        await Expect(Row(page, "echo")).ToBeVisibleAsync();
        using var kept = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/echo", issued.Token));

        await RowMenu.ChooseAsync(Row(page, "echo"), "Удалить");
        await Dialog(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Удалить" }).ClickAsync();
        await Expect(Row(page, "echo")).ToHaveCountAsync(0);
        using var gone = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/echo", issued.Token));
        using var other = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/docs", issued.Token));

        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        await Expect(Row(page, "docs")).ToContainTextAsync("1");
    }

    [Fact]
    public async Task Inbound_removed_from_the_command_line_meanwhile_is_reported_not_crashed_on()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await gateway.AddInboundAsync("echo", "https://echo.example.org/mcp");
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenInboundsAsync(session);
        await CliRunner.RunAsync(gateway.DataDir, "inbound", "remove", "echo");

        await Row(page, "echo").GetByRole(AriaRole.Switch).ClickAsync();

        await Expect(page.GetByText("Inbound «echo» не найден")).ToBeVisibleAsync();
        await Expect(Row(page, "echo")).ToHaveCountAsync(0);
    }
}

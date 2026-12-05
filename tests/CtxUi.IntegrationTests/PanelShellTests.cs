using System.Reflection;
using CtxUi.Server;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace CtxUi.IntegrationTests;

public class PanelShellTests
{
    [Fact]
    public async Task Panel_shows_the_ctx_ui_version()
    {
        var version = typeof(CtxUiOptions).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);

        await Expect(session.Page.GetByText($"Версия {version}", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Current_section_is_marked_in_the_navigation()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var navigation = session.Page.GetByRole(AriaRole.Navigation);

        await navigation.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Журнал" }).ClickAsync();

        await Expect(navigation.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Журнал" }))
            .ToHaveAttributeAsync("aria-current", "page");
        await Expect(navigation.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Обзор" })).Not
            .ToHaveAttributeAsync("aria-current", "page");
    }

    [Theory]
    [InlineData(841)]
    [InlineData(1280)]
    public async Task Desktop_navigation_centers_its_markers_on_the_rail_and_keeps_highlights_clear(int width)
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.SetViewportSizeAsync(width, 900);
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });

        var navigation = page.GetByRole(AriaRole.Navigation);
        var current = navigation.GetByRole(AriaRole.Link, new() { Name = "Журнал" });
        var hovered = navigation.GetByRole(AriaRole.Link, new() { Name = "Клиенты" });
        await current.ClickAsync();
        await Expect(current).ToHaveAttributeAsync("aria-current", "page");
        await hovered.HoverAsync();

        await page.WaitForFunctionAsync("""
            () => {
                const active = document.querySelector('.nav a[aria-current="page"]');
                const marker = document.querySelector('.nav .mark.placed');
                if (!active || !marker)
                    return false;
                const link = active.getBoundingClientRect();
                const square = marker.getBoundingClientRect();
                return Math.abs(square.y + square.height / 2 - link.y - link.height / 2) <= 0.1;
            }
            """, null, new() { Timeout = 2_000 });

        var railCenter = await page.GetByRole(AriaRole.Main).EvaluateAsync<double>("""
            main => {
                const rail = getComputedStyle(main, '::before');
                return main.getBoundingClientRect().left + parseFloat(rail.left) + parseFloat(rail.width) / 2;
            }
            """);
        var marker = (await navigation.Locator(".mark.placed").BoundingBoxAsync())!;
        Assert.Equal(railCenter, marker.X + marker.Width / 2, 1);
        var inactiveCenter = await hovered.EvaluateAsync<double>("""
            link => {
                const square = getComputedStyle(link, '::before');
                const transform = new DOMMatrixReadOnly(square.transform);
                return link.getBoundingClientRect().left + parseFloat(square.left) +
                    transform.m41 + parseFloat(square.width) / 2;
            }
            """);
        Assert.Equal(railCenter, inactiveCenter, 1);

        foreach (var link in new[] { current, hovered })
        {
            await Expect(link).ToHaveCSSAsync("background-color", "rgba(0, 0, 0, 0)");
            var clearSpace = await link.EvaluateAsync<double>("""
                link => parseFloat(getComputedStyle(link, '::after').right)
                """);
            Assert.True(clearSpace > 0);
        }
    }

    [Fact]
    public async Task On_a_narrow_screen_the_admin_name_opens_the_account_menu()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.SetViewportSizeAsync(390, 844);
        await Expect(page.GetByRole(AriaRole.Navigation)
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Клиенты" })).ToBeInViewportAsync();

        await page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "root" })
            .ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "Выйти" }).ClickAsync();

        await Expect(page.GetByText("Выйти из панели?")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Address_that_leads_nowhere_says_so_and_offers_the_way_back()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;

        await page.GotoAsync("no-such-page");

        await Expect(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Такой страницы нет" }))
            .ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Страница не найдена · ctx-ui");
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Вернуться на главную" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Обзор" })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Panel_asks_nothing_from_other_sites()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.OpenAsync(gateway);
        var foreign = new List<string>();
        session.Page.Request += (_, request) =>
        {
            if (!request.Url.StartsWith(gateway.BaseUrl, StringComparison.Ordinal))
                foreign.Add(request.Url);
        };

        await session.FillLoginAsync("root", session.Password);
        await Expect(session.Page.GetByRole(AriaRole.Navigation)).ToBeVisibleAsync();

        Assert.Empty(foreign);
    }

    [Fact]
    public async Task Lists_do_not_scroll_the_page_sideways_on_a_tablet()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await gateway.AddInboundAsync("learn", "https://learn.example.org/mcp");
        await gateway.AddInboundAsync("docs", "https://docs.example.org/mcp");
        await gateway.AddInboundAsync("github", "https://github.example.org/mcp");
        await gateway.AddClientAsync(
            "Бот проверки домашних заданий",
            ["learn", "docs", "github"],
            new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero),
            limits: new Core.Clients.ClientLimits(QuotaCalls: 5000));
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.SetViewportSizeAsync(768, 900);

        await page.GetByRole(AriaRole.Navigation)
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Клиенты" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Row)).ToHaveCountAsync(2);

        Assert.Equal(0, await page.EvaluateAsync<int>("scrollTo(innerWidth, scrollY) ?? scrollX"));
    }

    [Fact]
    public async Task Keyboard_focus_is_always_visible()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var link = session.Page.GetByRole(AriaRole.Navigation)
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Клиенты" });

        await link.FocusAsync();
        await session.Page.Keyboard.PressAsync("Shift+Tab");
        await session.Page.Keyboard.PressAsync("Tab");

        await Expect(link).ToBeFocusedAsync();
        await Expect(link).ToHaveCSSAsync("outline-style", "solid");
    }
}

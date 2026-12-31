using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Playwright;
using Microsoft.Extensions.DependencyInjection;
using CtxUi.Core.Usage;
using static CtxUi.IntegrationTests.JournalPages;
using static Microsoft.Playwright.Assertions;

namespace CtxUi.IntegrationTests;

public class PanelJournalFilterTests
{
    [Fact]
    public async Task Hiding_filters_keeps_the_draft_and_escape_restores_the_applied_method()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GotoAsync("journal?method=tools%2Flist");
        var method = page.Locator("[list=journal-methods]");
        var toggle = page.Locator(".journal-toggle button");
        await Expect(method).ToHaveValueAsync("tools/list");
        await method.FillAsync("tools/call");
        await toggle.PressAsync("Space");
        await Expect(method).ToBeHiddenAsync();
        await Expect(page.Locator(".crumbs")).ToContainTextAsync("tools/list");
        await toggle.PressAsync("Enter");
        await Expect(method).ToBeVisibleAsync();
        await Expect(method).ToHaveValueAsync("tools/call");
        await method.PressAsync("Escape");
        await Expect(method).ToHaveValueAsync("tools/list");
    }

    [Fact]
    public async Task Invalid_dates_focus_the_end_and_a_quick_range_clears_the_error()
    {
        await using var gateway = await GatewayHost.StartAsync();
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GotoAsync("journal");
        var dates = page.Locator(".journal-filters input[type=datetime-local]");
        await dates.First.FillAsync("2026-04-04T11:00");
        await dates.Last.FillAsync("2026-04-04T10:00");
        await page.Locator(".journal-filters [type=submit]").ClickAsync();
        await Expect(dates.Last).ToBeFocusedAsync();
        await Expect(page.Locator("#period-error")).ToBeVisibleAsync();
        await page.Locator(".journal-range button").First.ClickAsync();
        await Expect(page.Locator("#period-error")).ToBeHiddenAsync();
        await page.Locator(".journal-filters [type=submit]").ClickAsync();
        await Expect(page.Locator(".crumbs")).ToContainTextAsync("UTC");
    }

    [Fact]
    public async Task Period_tool_and_status_filters_keep_their_values_after_opening_a_client()
    {
        await using var gateway = await GatewayHost.StartAsync();
        var inbound = await gateway.AddInboundAsync("echo", "https://echo.example.org/mcp");
        var issued = await gateway.AddClientAsync("Иванов", ["echo"]);
        var now = DateTimeOffset.UtcNow;
        var failure = new UsageRecord(issued.Client.Id, inbound.Id, now, UsageRecord.ToolsCall, "search & find",
            35, UsageOutcome.UpstreamFailed)
        { Status = 500, RequestBytes = 120, ResponseBytes = 408 };
        await gateway.ArrangeAsync(services => services.GetRequiredService<UsageStore>().AppendAsync(
            Enumerable.Repeat(failure with { At = now.AddDays(-2) }, 200)
                .Prepend(failure with { At = now.AddDays(-2), Tool = "oldest" })
                .Prepend(failure with { At = now.AddDays(-2), Outcome = UsageOutcome.ToolSucceeded })
                .Append(failure with { Tool = "other" })
                .Append(failure with { Status = 502 })
                .Append(failure with { At = now.AddDays(2) })
                .Append(failure).ToArray()));
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GotoAsync($"journal?client={issued.Client.Id}&outcome=UpstreamFailed");

        var earlier = page.GetByRole(AriaRole.Button, new() { Name = "Показать более ранние" });
        await Expect(Rows(page).Locator("details")).ToHaveCountAsync(200);
        await Expect(Rows(page).Filter(new() { HasText = "tools/call oldest" })).ToHaveCountAsync(0);
        await earlier.ClickAsync();
        await Expect(Rows(page).Locator("details")).ToHaveCountAsync(205);
        await Expect(Rows(page).Filter(new() { HasText = "tools/call oldest" })).ToHaveCountAsync(1);
        await Expect(earlier).ToHaveCountAsync(0);
        await Expect(page.GetByText("Автообновление приостановлено при просмотре ранних событий.")).ToBeVisibleAsync();
        var historyUrl = page.Url;
        await page.GetByRole(AriaRole.Button, new() { Name = "К последним событиям" }).ClickAsync();
        await Expect(Rows(page).Locator("details")).ToHaveCountAsync(200);
        await Expect(earlier).ToBeVisibleAsync();
        Assert.Equal(historyUrl, page.Url);
        var from = page.GetByLabel("С (UTC)", new() { Exact = true });
        var until = page.GetByLabel("До (UTC)", new() { Exact = true });
        var tool = page.GetByLabel("Инструмент", new() { Exact = true });
        var status = page.GetByLabel("HTTP", new() { Exact = true });
        await from.FillAsync(now.AddDays(-1).ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture));
        await until.FillAsync(now.AddDays(1).ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture));
        await tool.FillAsync("search & find");
        await status.FillAsync("500");
        await page.GetByRole(AriaRole.Button, new() { Name = "Применить фильтры" }).ClickAsync();
        await Expect(Rows(page)).ToHaveCountAsync(3);
        await Expect(earlier).ToHaveCountAsync(0);
        var details = Rows(page).Locator("details");
        await details.Locator("summary").ClickAsync();
        await Expect(details.Locator("time")).ToHaveTextAsync(
            now.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture));
        await Expect(details.Locator("dd").Nth(1)).ToHaveTextAsync("500");
        await Expect(details.Locator("dd").Nth(2)).ToContainTextAsync("35");
        await Expect(details.Locator("dd").Nth(3)).ToHaveTextAsync("120");
        await Expect(details.Locator("dd").Nth(4)).ToHaveTextAsync("408");
        var journalUrl = page.Url;

        await Rows(page).GetByRole(AriaRole.Link, new() { Name = "Иванов" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Иванов" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Журнал клиента" }))
            .ToHaveAttributeAsync("href", $"journal?client={issued.Client.Id}");
        await page.GetByRole(AriaRole.Link, new() { Name = "Вернуться в журнал" }).ClickAsync();
        await Expect(Rows(page)).ToHaveCountAsync(3);
        Assert.Equal(journalUrl, page.Url);
        await Expect(tool).ToHaveValueAsync("search & find");
        await Expect(status).ToHaveValueAsync("500");

        await tool.FillAsync("missing");
        await page.GetByRole(AriaRole.Button, new() { Name = "Применить фильтры" }).ClickAsync();
        await Expect(page.GetByText("Нет событий, подходящих под фильтры.")).ToBeVisibleAsync();
        var clear = page.GetByRole(AriaRole.Link, new() { Name = "Сбросить фильтры" });
        await clear.ClickAsync();
        await Expect(Rows(page).Locator("details")).ToHaveCountAsync(200);
        await Expect(clear).ToHaveCountAsync(0);
        Assert.Empty(new Uri(page.Url).Query);
    }

    [Fact]
    public async Task Address_and_outcome_filters_combine_with_the_client_and_survive_reload()
    {
        await using var upstream = await FakeUpstream.StartAsync((app, _) => app.MapPost("/filtered", async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            if (body.Contains("rejected", StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                return;
            }

            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(FakeUpstream.Reply);
        }));
        await using var gateway = await GatewayHost.StartAsync();
        var echo = await gateway.AddInboundAsync("echo", upstream.BaseUrl + "/filtered");
        await gateway.AddInboundAsync("other", upstream.McpUrl);
        var ivanov = await gateway.AddClientAsync("Иванов", ["echo", "other"]);
        var petrov = await gateway.AddClientAsync("Петров", ["echo"]);
        await CallAsync(gateway, "echo", ivanov.Token, ToolCall("one"));
        await CallAsync(gateway, "other", ivanov.Token, ToolCall("two"));
        await CallAsync(gateway, "echo", petrov.Token, ToolCall("three"));
        await CallAsync(gateway, "echo", ivanov.Token, ToolCall("rejected"));
        await JournalHasAsync(gateway, 4);

        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GotoAsync($"journal?inbound={echo.Id}&outcome=ToolSucceeded");
        await Expect(Rows(page)).ToHaveCountAsync(4);

        await ChooseClientAsync(page, "Иванов");
        await Expect(Rows(page)).ToHaveCountAsync(3);
        await page.ReloadAsync();
        await Expect(Rows(page)).ToHaveCountAsync(3);
        await Expect(Rows(page).Filter(new LocatorFilterOptions { HasText = "tools/call one" })).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Combobox, new PageGetByRoleOptions { Name = "Исход" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new PageGetByRoleOptions { Name = "upstream отклонил" }).ClickAsync();
        await Expect(Rows(page).Filter(new LocatorFilterOptions { HasText = "tools/call rejected" })).ToBeVisibleAsync();
        await Expect(Rows(page)).ToHaveCountAsync(3);
    }

    [Fact]
    public async Task Journal_can_be_narrowed_to_one_client_and_widened_back_even_by_a_cut_off_link()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var gateway = await GatewayHost.StartAsync();
        await gateway.AddInboundAsync("echo", upstream.McpUrl);
        var ivanov = await gateway.AddClientAsync("Иванов", ["echo"]);
        var petrov = await gateway.AddClientAsync("Петров", ["echo"]);
        await CallAsync(gateway, "echo", ivanov.Token, ToolCall("echo"));
        await CallAsync(gateway, "echo", petrov.Token, ToolCall("echo"));
        await CallAsync(gateway, "echo", petrov.Token, ToolsList);
        await JournalHasAsync(gateway, 3);
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = await OpenJournalAsync(session);
        await Expect(Rows(page)).ToHaveCountAsync(5);

        await ChooseClientAsync(page, "Петров");
        await Expect(Rows(page)).ToHaveCountAsync(4);
        await Expect(Rows(page).Filter(new LocatorFilterOptions { HasText = "Иванов" })).ToHaveCountAsync(0);

        await ChooseClientAsync(page, "Все клиенты");
        await Expect(Rows(page)).ToHaveCountAsync(5);

        await page.GotoAsync("journal?client=1f0c2a");
        await Expect(Rows(page)).ToHaveCountAsync(5);
    }

    [Fact]
    public async Task Calls_of_a_removed_client_stay_and_are_marked_so()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var gateway = await GatewayHost.StartAsync();
        await gateway.AddInboundAsync("echo", upstream.McpUrl);
        var issued = await gateway.AddClientAsync("Иванов", ["echo"]);
        await CallAsync(gateway, "echo", issued.Token, ToolCall("echo"));
        await JournalHasAsync(gateway, 1);
        await CliRunner.RunAsync(gateway.DataDir, "client", "remove", "Иванов");
        await using var session = await PanelSession.SignInAsync(gateway);

        var page = await OpenJournalAsync(session);

        await Expect(Rows(page).Nth(2).GetByRole(AriaRole.Cell).Nth(1)).ToHaveTextAsync("удалён");
        await Expect(Rows(page).Nth(2).GetByRole(AriaRole.Cell).Nth(2)).ToHaveTextAsync("echo");
    }
}

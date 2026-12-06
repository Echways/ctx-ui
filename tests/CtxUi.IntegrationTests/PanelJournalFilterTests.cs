using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Playwright;
using static CtxUi.IntegrationTests.JournalPages;
using static Microsoft.Playwright.Assertions;

namespace CtxUi.IntegrationTests;

public class PanelJournalFilterTests
{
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

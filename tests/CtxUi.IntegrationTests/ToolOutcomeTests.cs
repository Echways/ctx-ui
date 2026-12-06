using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using CtxUi.Core.Clients;
using static Microsoft.Playwright.Assertions;
using CtxUi.Core.Metrics;
using CtxUi.Core.Usage;

namespace CtxUi.IntegrationTests;

public class ToolOutcomeTests
{
    private const string Batch = """
                                 [{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"first"}},
                                  {"jsonrpc":"2.0","id":"1","method":"tools/call","params":{"name":"second"}},
                                  {"jsonrpc":"2.0","id":"a\u0062","method":"tools/call","params":{"name":"third"}},
                                  {"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"missing"}}]
                                 """;

    private const string BatchReply = """
                                      [{"jsonrpc":"2.0","id":"ab","result":{"content":[]}},
                                       {"jsonrpc":"2.0","id":"1","result":{"content":[],"isError":true}},
                                       {"jsonrpc":"2.0","id":1e0,"error":{"code":-32602,"message":"Invalid params"}},
                                       {"jsonrpc":"2.0","id":5,"result":{"content":[]}}]
                                      """;

    [Fact]
    public async Task Batch_results_are_matched_by_typed_id_in_the_journal_and_metrics()
    {
        await using var upstream = await FakeUpstream.StartAsync((app, _) =>
            app.MapPost("/results", () => Results.Text(BatchReply, "application/json")));
        await using var gateway = await GatewayHost.StartAsync();
        await gateway.AddInboundAsync("results", upstream.BaseUrl + "/results");
        var client = await gateway.AddClientAsync("client", ["results"], limits: ClientLimits.None with { QuotaCalls = 4 });

        using var response = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/results", client.Token, Batch));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(BatchReply, await response.Content.ReadAsStringAsync());
        var lines = await JournalAsync(gateway, 4);
        Assert.Equal(
            [("first", UsageOutcome.RpcError), ("second", UsageOutcome.ToolError),
                ("third", UsageOutcome.ToolSucceeded), ("missing", UsageOutcome.ToolUnconfirmed)],
            lines.OrderBy(line => line.Id).Select(line => (line.Tool, line.Outcome)));
        Assert.All(lines, line => Assert.Equal(200, line.Status));

        var report = await gateway.ChangeAsync(services =>
            services.GetRequiredService<MetricsService>().LoadAsync(MetricsFilter.All));
        Assert.Equal(2, report.Totals.Errors);
        Assert.Equal(new ToolResultStats(1, 1, 1, 1), report.Totals.ToolResults);
        Assert.Equal(1, report.Funnel.Succeeded);
        Assert.Equal(2, report.Errors.Count);

        using var next = await gateway.Http.SendAsync(
            GatewayHost.Post("/mcp/results", client.Token, JournalPages.ToolCall("next")));
        Assert.Equal(UsageOutcome.QuotaExhausted, (await JournalAsync(gateway, 5))[0].Outcome);

        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.GotoAsync("metrics");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Результаты вызовов инструментов" })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "tools/call second" }).ClickAsync();
        await Expect(page.GetByText("ошибка инструмента HTTP 200", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Sse_events_reach_the_client_before_the_tool_result_is_available()
    {
        const string progress = "data: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}\r\n\r\n";
        const string result = ": heartbeat\rdata: {\"jsonrpc\":\"2.0\",\rdata: \"id\":1,\"result\":{\"content\":[],\"isError\":true}}\r\r";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var upstream = await FakeUpstream.StartAsync((app, _) => app.MapPost("/stream", async context =>
        {
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync(progress);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await release.Task.WaitAsync(context.RequestAborted);
            var split = result.IndexOf("true", StringComparison.Ordinal) + 2;
            await context.Response.WriteAsync(result[..split]);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await context.Response.WriteAsync(result[split..]);
        }));
        await using var gateway = await GatewayHost.StartAsync();
        await gateway.AddInboundAsync("stream", upstream.BaseUrl + "/stream");
        var client = await gateway.AddClientAsync("client", ["stream"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var request = GatewayHost.Post("/mcp/stream", client.Token, JournalPages.ToolCall("stream"));

        try
        {
            using var response = await gateway.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
            var first = new char[progress.Length];
            Assert.Equal(first.Length, await reader.ReadBlockAsync(first.AsMemory(), timeout.Token));
            Assert.Equal(progress, new string(first));
            release.SetResult();
            Assert.Equal(result, await reader.ReadToEndAsync(timeout.Token));
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Equal(UsageOutcome.ToolError, Assert.Single(await JournalAsync(gateway, 1)).Outcome);
    }

    [Fact]
    public async Task Oversized_sse_event_is_forwarded_and_the_next_result_is_still_counted()
    {
        var large = "data: " + new string('x', 1024 * 1024) + "\n\n";
        const string result = """data: {"jsonrpc":"2.0","id":1,"result":{"structuredContent":{"count":1}}}""";
        var stream = large + result + "\n\n";
        await using var upstream = await FakeUpstream.StartAsync((app, _) =>
            app.MapPost("/stream", () => Results.Text(stream, "text/event-stream")));
        await using var gateway = await GatewayHost.StartAsync();
        await gateway.AddInboundAsync("stream", upstream.BaseUrl + "/stream");
        var client = await gateway.AddClientAsync("client", ["stream"]);

        using var response = await gateway.Http.SendAsync(
            GatewayHost.Post("/mcp/stream", client.Token, JournalPages.ToolCall("stream")));

        Assert.Equal(stream, await response.Content.ReadAsStringAsync());
        Assert.Equal(UsageOutcome.ToolSucceeded, Assert.Single(await JournalAsync(gateway, 1)).Outcome);
    }

    private static async Task<List<UsageEvent>> JournalAsync(GatewayHost gateway, int count)
    {
        await JournalPages.JournalHasAsync(gateway, count);
        return await gateway.ChangeAsync(services => services.GetRequiredService<UsageStore>().RecentAsync(null, 10));
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using static CtxUi.IntegrationTests.JournalPages;

namespace CtxUi.IntegrationTests;

[CollectionDefinition("OpenTelemetry", DisableParallelization = true)]
public class TelemetryCollection;

[Collection("OpenTelemetry")]
public class TelemetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Gateway_metrics_reach_an_otlp_collector_without_client_identifiers(bool metricsEndpoint)
    {
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var collector = await FakeUpstream.StartAsync((app, _) => app.MapPost("/v1/metrics", async context =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            var metrics = Encoding.UTF8.GetString(body.ToArray());
            if (metrics.Contains("tools/call", StringComparison.Ordinal) &&
                metrics.Contains("_OTHER", StringComparison.Ordinal) &&
                metrics.Contains("TokenMissing", StringComparison.Ordinal) &&
                metrics.Contains("DELETE", StringComparison.Ordinal))
                received.TrySetResult(metrics);
            context.Response.ContentType = "application/x-protobuf";
        }));
        await using var upstream = await FakeUpstream.StartAsync();
        await using var gateway = await GatewayHost.StartAsync(builder =>
        {
            if (metricsEndpoint)
                builder.Configuration["OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"] = collector.BaseUrl + "/v1/metrics";
            else
                builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = collector.BaseUrl;
            builder.Configuration["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf";
            builder.Configuration["OTEL_METRIC_EXPORT_INTERVAL"] = "100";
        });
        var upstreamUrl = new UriBuilder(upstream.McpUrl) { Host = "localhost" };
        await gateway.AddInboundAsync("private-inbound", upstreamUrl.Uri.AbsoluteUri);
        var client = await gateway.AddClientAsync("private-client", ["private-inbound"]);

        using var rejected = await gateway.Http.GetAsync("/mcp/private-inbound");
        using var transport = new HttpRequestMessage(HttpMethod.Delete, "/mcp/private-inbound");
        transport.Headers.Authorization = new AuthenticationHeaderValue("Bearer", client.Token);
        using var forwarded = await gateway.Http.SendAsync(transport);
        const string extraMethod = """{"jsonrpc":"2.0","id":2,"method":"private-method"}""";
        using var batch = await gateway.Http.SendAsync(GatewayHost.Post("/mcp/private-inbound", client.Token,
            $"[{ToolCall("private-tool")},{extraMethod}]"));

        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, forwarded.StatusCode);
        Assert.Equal(HttpStatusCode.OK, batch.StatusCode);
        var metrics = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("ctxui.gateway.request.duration", metrics);
        Assert.Contains("ctxui.gateway.request.body.size", metrics);
        Assert.Contains("ctxui.gateway.response.body.size", metrics);
        Assert.Contains("http.server.request.duration", metrics);
        Assert.Contains("TokenMissing", metrics);
        Assert.Contains("DELETE", metrics);
        Assert.Contains("ctxui.gateway.rpc.messages", metrics);
        Assert.Contains("tools/call", metrics);
        Assert.Contains("ToolSucceeded", metrics);
        Assert.Contains("_OTHER", metrics);
        Assert.DoesNotContain("http.client.request.duration", metrics);
        Assert.DoesNotContain("localhost", metrics);
        Assert.DoesNotContain("private-method", metrics);
        Assert.DoesNotContain("private-client", metrics);
        Assert.DoesNotContain("private-inbound", metrics);
        Assert.DoesNotContain("private-tool", metrics);
        Assert.DoesNotContain(client.Token, metrics);
    }
}

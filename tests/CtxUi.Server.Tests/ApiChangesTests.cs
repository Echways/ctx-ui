using Microsoft.AspNetCore.Http;
using CtxUi.Core.Routing;
using CtxUi.Server.Api;

namespace CtxUi.Server.Tests;

public class ApiChangesTests
{
    [Fact]
    public async Task Disconnect_after_commit_does_not_cancel_routing_refresh()
    {
        using var cancellation = new CancellationTokenSource();
        var http = new DefaultHttpContext { RequestAborted = cancellation.Token };
        http.Request.Method = HttpMethods.Put;
        var routing = new Refresh();
        var filter = new ApiChanges(routing);

        await filter.InvokeAsync(EndpointFilterInvocationContext.Create(http), _ =>
        {
            cancellation.Cancel();
            return ValueTask.FromResult<object?>(Results.Ok());
        });

        Assert.True(routing.Refreshed);
    }

    private sealed class Refresh : IRoutingRefresh
    {
        public bool Refreshed { get; private set; }

        public Task RefreshAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Refreshed = true;
            return Task.CompletedTask;
        }
    }
}

using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using CtxUi.Core.Routing;
using Yarp.ReverseProxy.Forwarder;

namespace CtxUi.Gateway;

public enum ForwardOutcome
{
    Completed,
    ClientAborted,
    UpstreamFailed
}

public readonly record struct Forwarded(ForwardOutcome Outcome, long ResponseBytes);

public sealed partial class HttpUpstream(IHttpForwarder forwarder, ILogger<HttpUpstream> logger) : IDisposable
{
    private readonly HttpMessageInvoker _client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
        EnableMultipleHttp2Connections = true,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    });

    public Task<Forwarded> ForwardAsync(HttpContext context, InboundRoute route, ClientAccess client) =>
        ForwardAsync(context, route, client, null);

    internal async Task<Forwarded> ForwardAsync(
        HttpContext context, InboundRoute route, ClientAccess client, RpcToolResponses? responses)
    {
        var traffic = new ResponseTraffic();
        context.Features.Set(traffic);
        try
        {
            var outcome = await SendAsync(context, route, client, responses);
            if (outcome == ForwardOutcome.Completed && context.Response.Body is RpcResponseStream body)
                body.Finish();
            return new Forwarded(outcome, traffic.Bytes);
        }
        finally
        {
            if (context.Response.Body is RpcResponseStream body)
            {
                context.Response.Body = body.Inner;
                await body.DisposeAsync();
            }
        }
    }

    public void Dispose()
    {
        _client.Dispose();
    }

    private async Task<ForwardOutcome> SendAsync(
        HttpContext context, InboundRoute route, ClientAccess client, RpcToolResponses? responses)
    {
        var config = new ForwarderRequestConfig { ActivityTimeout = route.RequestTimeout };
        var error = await forwarder.SendAsync(
            context,
            route.Url.GetLeftPart(UriPartial.Authority),
            _client,
            config,
            new UpstreamTransformer(route, client, responses));

        switch (error)
        {
            case ForwarderError.None:
                return ForwardOutcome.Completed;
            case ForwarderError.RequestCanceled
                or ForwarderError.RequestBodyCanceled
                or ForwarderError.RequestBodyClient
                or ForwarderError.ResponseBodyCanceled
                or ForwarderError.ResponseBodyClient:
                ClientAborted(logger, route.Slug, error);
                return ForwardOutcome.ClientAborted;
            default:
                UpstreamFailed(logger, route.Slug, error,
                    context.Features.Get<IForwarderErrorFeature>()?.Exception?.Message);
                return ForwardOutcome.UpstreamFailed;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "inbound {Slug}: the client aborted the request ({Error})")]
    private static partial void ClientAborted(ILogger logger, string slug, ForwarderError error);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "inbound {Slug}: the upstream did not answer ({Error}): {Reason}")]
    private static partial void UpstreamFailed(ILogger logger, string slug, ForwarderError error, string? reason);
}

using System.Diagnostics;
using System.Diagnostics.Metrics;
using CtxUi.Core.Usage;

namespace CtxUi.Gateway;

public sealed class GatewayMetrics
{
    public const string MeterName = "CtxUi.Gateway";

    private readonly Histogram<double> _duration;
    private readonly Counter<long> _messages;
    private readonly Histogram<long> _requestSize;
    private readonly Histogram<long> _responseSize;

    public GatewayMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _duration = meter.CreateHistogram<double>("ctxui.gateway.request.duration", "s", "Time spent handling a gateway request");
        _messages = meter.CreateCounter<long>("ctxui.gateway.rpc.messages", "{message}", "JSON-RPC messages handled by the gateway");
        _requestSize = meter.CreateHistogram<long>("ctxui.gateway.request.body.size", "By", "POST bodies read by the gateway");
        _responseSize = meter.CreateHistogram<long>("ctxui.gateway.response.body.size", "By", "Response bodies sent by the gateway after forwarding or quota rejection");
    }

    internal void RecordRequest(string method, int? status, string outcome, TimeSpan duration)
    {
        var tags = new TagList
        {
            { "http.request.method", HttpMethod(method) },
            { "ctxui.outcome", outcome }
        };
        if (status is { } code)
            tags.Add("http.response.status_code", code);

        _duration.Record(duration.TotalSeconds, tags);
    }

    internal void RecordRequestBody(int bytes) => _requestSize.Record(bytes);

    internal void RecordResponseBody(string method, long bytes) =>
        _responseSize.Record(bytes, new KeyValuePair<string, object?>("http.request.method", HttpMethod(method)));

    internal void RecordRpc(RpcEnvelope envelope, UsageOutcome outcome)
    {
        if (!_messages.Enabled)
            return;

        var result = outcome.ToString();
        foreach (var call in envelope.Calls)
        {
            var method = call.Method switch
            {
                "initialize" or "ping" or "notifications/initialized" or "notifications/cancelled"
                    or "tools/list" or UsageRecord.ToolsCall or "resources/list" or "resources/templates/list"
                    or "resources/read" or "resources/subscribe" or "resources/unsubscribe"
                    or "prompts/list" or "prompts/get" or "completion/complete" or "logging/setLevel" => call.Method,
                _ => "_OTHER"
            };
            _messages.Add(1, new KeyValuePair<string, object?>("rpc.method", method),
                new KeyValuePair<string, object?>("ctxui.outcome", result));
        }
    }

    private static string HttpMethod(string method) => method switch
    {
        "GET" or "POST" or "DELETE" or "HEAD" or "OPTIONS" or "PUT" or "PATCH" or "CONNECT" or "TRACE" => method,
        _ => "_OTHER"
    };
}

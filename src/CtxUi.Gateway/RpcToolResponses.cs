using System.Text.Json;
using CtxUi.Core.Usage;

namespace CtxUi.Gateway;

internal sealed class RpcToolResponses
{
    internal const int MaxMessageBytes = 1024 * 1024;

    private readonly Dictionary<RpcId, RpcCall> _pending;
    private readonly Dictionary<RpcCall, UsageOutcome> _results = new(ReferenceEqualityComparer.Instance);

    public RpcToolResponses(RpcEnvelope envelope)
    {
        var identified = new Dictionary<RpcId, RpcCall?>();
        foreach (var call in envelope.Calls)
        {
            if (call.Id is not { } raw || ReadId(raw) is not { } id)
                continue;

            if (!identified.TryAdd(id, call))
                identified[id] = null;
        }

        _pending = identified.Where(entry => entry.Value?.IsToolCall == true)
            .ToDictionary(entry => entry.Key, entry => entry.Value!);
    }

    public bool HasPending => _pending.Count > 0;

    public UsageOutcome For(RpcCall call, UsageOutcome transport)
    {
        if (_results.TryGetValue(call, out var result))
            return result;

        return transport == UsageOutcome.Ok && call.IsToolCall ? UsageOutcome.ToolUnconfirmed : transport;
    }

    public void Observe(ReadOnlyMemory<byte> message)
    {
        if (!HasPending || message.IsEmpty)
            return;

        if (message.Span.StartsWith("\uFEFF"u8))
            message = message[3..];

        try
        {
            using var document = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 256 });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
                foreach (var response in root.EnumerateArray())
                    ObserveResponse(response);
            else
                ObserveResponse(root);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
        }
    }

    private static RpcId? ReadId(string raw)
    {
        try
        {
            return RpcId.Read(JsonSerializer.Deserialize<JsonElement>(raw));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private void ObserveResponse(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("jsonrpc", out var version) ||
            version.ValueKind != JsonValueKind.String || !version.ValueEquals("2.0") ||
            response.TryGetProperty("method", out _) ||
            !response.TryGetProperty("id", out var id) ||
            RpcId.Read(id) is not { } key)
            return;

        if (Classify(response) is { } result && _pending.Remove(key, out var call))
            _results.Add(call, result);
    }

    private static UsageOutcome? Classify(JsonElement response)
    {
        var hasError = response.TryGetProperty("error", out var error);
        var hasResult = response.TryGetProperty("result", out var result);
        if (hasError == hasResult)
            return null;

        if (hasError)
            return error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number &&
                code.TryGetInt64(out _) && error.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.String ? UsageOutcome.RpcError : null;

        if (result.ValueKind != JsonValueKind.Object)
            return null;

        if (result.TryGetProperty("isError", out var flag))
        {
            if (flag.ValueKind == JsonValueKind.True)
                return UsageOutcome.ToolError;
            if (flag.ValueKind != JsonValueKind.False)
                return null;
        }

        var hasContent = result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array;
        var hasStructuredContent = result.TryGetProperty("structuredContent", out var structured) &&
                                   structured.ValueKind == JsonValueKind.Object;
        return hasContent || hasStructuredContent ? UsageOutcome.ToolSucceeded : null;
    }

    private readonly record struct RpcId(JsonElement Value, string? Text)
    {
        public static RpcId? Read(JsonElement id)
        {
            try
            {
                return id.ValueKind switch
                {
                    JsonValueKind.String => new RpcId(id, id.GetString()),
                    JsonValueKind.Number => new RpcId(id, null),
                    _ => null
                };
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        public bool Equals(RpcId other) => Text is not null
            ? string.Equals(Text, other.Text, StringComparison.Ordinal)
            : other.Text is null && JsonElement.DeepEquals(Value, other.Value);

        public override int GetHashCode() => Text is not null
            ? StringComparer.Ordinal.GetHashCode(Text)
            : Value.TryGetDouble(out var number) ? number.GetHashCode() : 0;
    }
}

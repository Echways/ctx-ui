using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using CtxUi.Core.Routing;
using CtxUi.Core.Settings;
using CtxUi.Core.Inbounds;
using CtxUi.Core.SignIn;
using CtxUi.Core.Usage;

namespace CtxUi.Gateway;

public sealed partial class GatewayHandler(
    SnapshotStore store,
    CredentialReader reader,
    IOptions<PublicEndpointOptions> options,
    HttpUpstream upstream,
    ClientTouch touch,
    DeviceTouch deviceTouch,
    ClientLimiter limiter,
    QuotaLedger ledger,
    UsageJournal journal,
    GatewayMetrics metrics,
    TimeProvider clock,
    ILogger<GatewayHandler> logger)
{
    public async Task HandleAsync(HttpContext context)
    {
        var started = clock.GetTimestamp();
        string? outcome = null;
        try
        {
            outcome = await RouteAsync(context);
        }
        finally
        {
            var aborted = context.RequestAborted.IsCancellationRequested;
            int? status = context.Response.HasStarted || (outcome is not null && !aborted)
                ? context.Response.StatusCode
                : aborted ? null : StatusCodes.Status500InternalServerError;
            metrics.RecordRequest(context.Request.Method, status, outcome ?? (aborted ? "ClientAborted" : "Unhandled"),
                clock.GetElapsedTime(started));
        }
    }

    private async Task<string> RouteAsync(HttpContext context)
    {
        var slug = (string)context.Request.RouteValues["slug"]!;
        var now = clock.GetUtcNow();
        var snapshot = store.Current;
        var endpoints = snapshot.PublicEndpoints;
        var publicUrl = endpoints.ForRequest(context.Request.Scheme, context.Request.Host.Value);
        if (publicUrl is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return "HostNotFound";
        }

        var active = snapshot.SignIn.IsActive(options.Value.Issuer) && OAuthAvailability.IsAllowed(publicUrl);
        var resource = Slug.IsValid(slug)
            ? OAuthResource.For(publicUrl, slug)
            : null;
        var credential = await reader.ReadAsync(context, resource, active, context.RequestAborted);
        var decision = snapshot.Authorize(credential, slug, now);

        var outcome = decision.Status.ToString();
        if (decision.Status == AccessStatus.Allowed)
            outcome = (await ServeAsync(context, decision, now)).ToString();
        else
            await Rejection.WriteAsync(context, decision, active && Slug.IsValid(slug) && (snapshot.Route(slug) is not null || endpoints.Legacy)
                ? OAuthResource.MetadataUrl(publicUrl, slug)
                : null);

        Served(
            logger,
            context.Request.Method,
            decision.Route?.Slug ?? "?",
            decision.Client?.Name ?? "-",
            outcome,
            context.Response.StatusCode);
        return outcome;
    }

    private static long Share(long total, int parts, int part)
    {
        return total / parts + (part < total % parts ? 1 : 0);
    }

    private static UsageOutcome Outcome(ForwardOutcome forward, int status)
    {
        return forward switch
        {
            ForwardOutcome.ClientAborted => UsageOutcome.ClientAborted,
            ForwardOutcome.UpstreamFailed => UsageOutcome.UpstreamFailed,
            _ when status >= StatusCodes.Status500InternalServerError => UsageOutcome.UpstreamFailed,
            _ when status >= StatusCodes.Status400BadRequest => UsageOutcome.UpstreamRejected,
            _ => UsageOutcome.Ok
        };
    }

    private async Task<UsageOutcome> ServeAsync(HttpContext context, AccessDecision decision, DateTimeOffset now)
    {
        var (route, client, deviceId) = (decision.Route!, decision.Client!, decision.DeviceId);
        touch.Touch(client.Id, now);
        if (deviceId is { } device)
            deviceTouch.Touch(device, now);

        using var rate = limiter.AcquireRate(client);
        if (!rate.IsAcquired)
        {
            await Rejection.WriteRateLimitedAsync(context, ClientLimiter.SecondsUntilNextRequest(client));
            return Refused(UsageOutcome.RateLimited);
        }

        if (!HttpMethods.IsPost(context.Request.Method))
        {
            var forwarded = await upstream.ForwardAsync(context, route, client);
            metrics.RecordResponseBody(context.Request.Method, forwarded.ResponseBytes);
            return Outcome(forwarded.Outcome, context.Response.StatusCode);
        }

        using var slot = await limiter.AcquireSlotAsync(client, context.RequestAborted);
        if (!slot.IsAcquired)
        {
            await Rejection.WriteBusyAsync(context);
            return Refused(UsageOutcome.ConcurrencyLimited);
        }

        var started = clock.GetTimestamp();
        var body = await RequestBody.ReadAsync(context.Request, route.MaxBodyBytes, context.RequestAborted);
        if (body.Status == BodyStatus.Aborted)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return UsageOutcome.ClientAborted;
        }

        if (body.Status == BodyStatus.TooLarge)
        {
            await Rejection.WriteBodyTooLargeAsync(context, route.MaxBodyBytes);
            return Refused(UsageOutcome.BodyTooLarge);
        }

        metrics.RecordRequestBody(body.Bytes.Count);
        if (RpcEnvelope.Read(body.Bytes) is not { } envelope)
        {
            await Rejection.WriteNotJsonRpcAsync(context);
            return Refused(UsageOutcome.NotJsonRpc);
        }

        UsageOutcome outcome;
        long responseBytes;
        RpcToolResponses? responses = null;
        var charge = envelope.ToolCalls > 0 ? ledger.Charge(client, envelope.ToolCalls, now) : (QuotaCharge?)null;
        if (charge is { Accepted: false } refused)
        {
            await Rejection.WriteQuotaExhaustedAsync(context, envelope, QuotaRefusal.Text(refused, now));
            outcome = UsageOutcome.QuotaExhausted;
            responseBytes = context.Response.ContentLength ?? 0;
        }
        else
        {
            context.Request.Body = new MemoryStream(body.Bytes.Array!, body.Bytes.Offset, body.Bytes.Count, false);
            if (envelope.ToolCalls > 0)
                responses = new RpcToolResponses(envelope);
            var forwarded = await upstream.ForwardAsync(context, route, client, responses);
            outcome = Outcome(forwarded.Outcome, context.Response.StatusCode);
            responseBytes = forwarded.ResponseBytes;
            if (charge is { } accepted && outcome is UsageOutcome.UpstreamRejected or UsageOutcome.UpstreamFailed)
                ledger.Refund(client.Id, accepted);
        }

        metrics.RecordResponseBody(context.Request.Method, responseBytes);

        var duration = (int)Math.Min(int.MaxValue, clock.GetElapsedTime(started).TotalMilliseconds);
        var parts = envelope.Calls.Count(call => call.Method is not null);
        var part = 0;
        foreach (var call in envelope.Calls)
        {
            var result = responses?.For(call, outcome) ?? outcome;
            metrics.RecordRpc(call, result);
            if (call.Method is null)
                continue;

            journal.Record(new UsageRecord(client.Id, route.Id, now, call.Method, call.Tool, duration, result, deviceId)
            {
                Status = context.Response.StatusCode,
                RequestBytes = (int)Share(body.Bytes.Count, parts, part),
                ResponseBytes = Share(responseBytes, parts, part)
            });
            part++;
        }

        return outcome;

        UsageOutcome Refused(UsageOutcome reason)
        {
            journal.Record(new UsageRecord(client.Id, route.Id, now, null, null, 0, reason, deviceId)
            { Status = context.Response.StatusCode });
            return reason;
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "{Method} /mcp/{Slug} client={Client} outcome={Outcome} status={StatusCode}")]
    private static partial void Served(ILogger logger, string method, string slug, string client, object outcome,
        int statusCode);
}

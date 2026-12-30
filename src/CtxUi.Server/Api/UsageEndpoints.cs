using Microsoft.AspNetCore.Http.HttpResults;
using CtxUi.Core.ApiKeys;
using CtxUi.Core;
using CtxUi.Core.Clients;
using CtxUi.Core.Inbounds;
using CtxUi.Core.Metrics;
using CtxUi.Core.Usage;

namespace CtxUi.Server.Api;

public sealed record UsageLine(
    long Id,
    DateTimeOffset At,
    Guid ClientId,
    string? Client,
    Guid InboundId,
    string? Inbound,
    string Method,
    string? Tool,
    int DurationMs,
    UsageOutcome Outcome,
    int Status,
    int RequestBytes,
    long ResponseBytes);

public static class UsageEndpoints
{
    public static void MapUsage(this RouteGroupBuilder api)
    {
        api.MapGet("/overview", OverviewAsync)
            .Requires(ApiPermissions.UsageRead).WithTags("usage")
            .WithSummary("Same as the Overview page: the last day and the last 7 days");
        api.MapGet("/metrics", MetricsAsync)
            .Requires(ApiPermissions.UsageRead).WithTags("usage")
            .WithSummary(
                "Metrics of a period, optionally narrowed to a client, an inbound and a tool; days are 1, 7, 30 or 90 within the log retention, 7 by default");
        var usage = api.MapGroup("/usage").WithTags("usage");
        usage.MapGet("/days", DaysAsync)
            .Requires(ApiPermissions.UsageRead).WithSummary("Daily totals, UTC; days from 1 to 3650, 7 by default");
        usage.MapGet("/log", LogAsync)
            .Requires(ApiPermissions.UsageLog).WithSummary("Recent calls, newest first; limit from 1 to 1000, 50 by default");
    }

    private static async Task<Ok<Overview>> OverviewAsync(OverviewService overview, CancellationToken ct)
    {
        return TypedResults.Ok(await overview.LoadAsync(ct));
    }

    private static async Task<Ok<MetricsReport>> MetricsAsync(
        int? days, Guid? clientId, Guid? inboundId, string? tool, MetricsService metrics, CancellationToken ct)
    {
        return TypedResults.Ok(await metrics.LoadAsync(new MetricsFilter(clientId, inboundId, tool), days, ct));
    }

    private static async Task<Ok<List<DailyTotal>>> DaysAsync(
        Guid? clientId, int? days, UsageStore usage, ClientService clients, TimeProvider clock, CancellationToken ct)
    {
        var span = InRange("days", days ?? UsageStore.DefaultDays, UsageStore.MaxDays);
        await EnsureClientAsync(clients, clientId, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return TypedResults.Ok(await usage.DailyAsync(clientId, today.AddDays(1 - span), ct));
    }

    private static async Task<Ok<List<UsageLine>>> LogAsync(
        Guid? clientId, int? limit, UsageStore usage, ClientService clients, InboundService inbounds,
        CancellationToken ct)
    {
        var count = InRange("limit", limit ?? UsageStore.DefaultLines, UsageStore.MaxLines);
        await EnsureClientAsync(clients, clientId, ct);
        var names = await clients.NamesAsync(ct);
        var slugs = await inbounds.SlugsAsync(ct);
        var lines = await usage.RecentAsync(clientId, count, ct);
        return TypedResults.Ok(lines
            .Select(line => new UsageLine(
                line.Id,
                line.At,
                line.ClientId,
                names.GetValueOrDefault(line.ClientId),
                line.InboundId,
                slugs.GetValueOrDefault(line.InboundId),
                line.Method,
                line.Tool,
                line.DurationMs,
                line.Outcome,
                line.Status,
                line.RequestBytes,
                line.ResponseBytes))
            .ToList());
    }

    private static async Task EnsureClientAsync(ClientService clients, Guid? clientId, CancellationToken ct)
    {
        if (clientId is { } id)
            await clients.GetAsync(id, ct);
    }

    private static int InRange(string name, int value, int max)
    {
        return value >= 1 && value <= max
            ? value
            : throw new DomainException(string.Format(ServerText.NumberInRange, name, max));
    }
}

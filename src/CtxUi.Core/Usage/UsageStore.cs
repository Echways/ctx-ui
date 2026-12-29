using Microsoft.EntityFrameworkCore;
using CtxUi.Core.Data;

namespace CtxUi.Core.Usage;

public sealed class UsageStore(CtxUiDbContext db)
{
    public const int DefaultDays = 7;
    public const int MaxDays = 3_650;
    public const int DefaultLines = 50;
    public const int MaxLines = 1_000;

    public async Task AppendAsync(IReadOnlyCollection<UsageRecord> records, CancellationToken ct = default)
    {
        if (records.Count == 0)
            return;

        foreach (var record in records.Where(record => record.Method is not null))
            db.UsageEvents.Add(new UsageEvent
            {
                ClientId = record.ClientId,
                InboundId = record.InboundId,
                At = record.At,
                Method = record.Method!,
                Tool = record.Tool,
                DurationMs = record.DurationMs,
                Outcome = record.Outcome,
                DeviceId = record.DeviceId,
                Status = record.Status,
                RequestBytes = record.RequestBytes,
                ResponseBytes = record.ResponseBytes
            });

        await AddUpDaysAsync(records, ct);
        await AddUpRefusalsAsync(records.Where(record => record.Method is null).ToList(), ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> PruneAsync(DateTimeOffset olderThan, CancellationToken ct = default)
    {
        return await db.UsageEvents.Where(usage => usage.At < olderThan).ExecuteDeleteAsync(ct)
               + await db.UsageRefusals.Where(refusal => refusal.Minute < olderThan).ExecuteDeleteAsync(ct);
    }

    public Task<List<UsageEvent>> RecentAsync(Guid? clientId, int limit, CancellationToken ct = default)
    {
        return RecentAsync(new UsageFilter(ClientId: clientId), limit, ct);
    }

    public Task<List<UsageEvent>> RecentAsync(Guid? clientId, Guid? inboundId, UsageOutcome? outcome, int limit,
        CancellationToken ct = default)
    {
        return RecentAsync(new UsageFilter(clientId, inboundId, outcome), limit, ct);
    }

    public Task<List<UsageEvent>> RecentAsync(UsageFilter filter, int limit, CancellationToken ct = default)
        => ReadEventsAsync(filter, limit, null, ct);

    public Task<List<UsageEvent>> EarlierAsync(UsageFilter filter, long beforeId, int limit,
        CancellationToken ct = default)
        => ReadEventsAsync(filter, limit, beforeId, ct);

    private Task<List<UsageEvent>> ReadEventsAsync(UsageFilter filter, int limit, long? beforeId, CancellationToken ct)
    {
        var events = db.UsageEvents.AsNoTracking();
        if (beforeId is { } cursor)
            events = events.Where(usage => usage.Id < cursor);
        if (filter.ClientId is { } client)
            events = events.Where(usage => usage.ClientId == client);
        if (filter.InboundId is { } inbound)
            events = events.Where(usage => usage.InboundId == inbound);
        if (filter.Outcome is { } result)
            events = events.Where(usage => usage.Outcome == result);
        if (filter.From is { } from)
            events = events.Where(usage => usage.At >= from);
        if (filter.Until is { } until)
            events = events.Where(usage => usage.At < until);
        if (filter.Method is { } method)
            events = events.Where(usage => usage.Method == method);
        if (filter.Tool is { } tool)
            events = events.Where(usage => usage.Method == UsageRecord.ToolsCall && usage.Tool == tool);
        else if (filter.WithoutTool)
            events = events.Where(usage => usage.Tool == null);
        if (filter.Status is { } status)
            events = events.Where(usage => usage.Status == status);

        return events.OrderByDescending(usage => usage.Id).Take(limit).ToListAsync(ct);
    }

    public Task<List<UsageDaily>> DaysAsync(DateOnly from, DateOnly to, Guid? clientId, CancellationToken ct = default)
    {
        var days = db.UsageDays.AsNoTracking().Where(daily => daily.Day >= from && daily.Day <= to);
        if (clientId is { } id)
            days = days.Where(daily => daily.ClientId == id);

        return days.OrderBy(daily => daily.Day).ToListAsync(ct);
    }

    public Task<List<DailyTotal>> DailyAsync(Guid? clientId, DateOnly from, CancellationToken ct = default)
    {
        var days = db.UsageDays.AsNoTracking().Where(daily => daily.Day >= from);
        if (clientId is { } id)
            days = days.Where(daily => daily.ClientId == id);

        return days
            .GroupBy(daily => daily.Day)
            .OrderBy(group => group.Key)
            .Select(group => new DailyTotal(
                group.Key,
                group.Sum(daily => daily.Calls),
                group.Sum(daily => daily.ToolCalls),
                group.Sum(daily => daily.Errors),
                group.Sum(daily => daily.Refused),
                group.Sum(daily => daily.DurationMs)))
            .ToListAsync(ct);
    }

    private async Task AddUpDaysAsync(IReadOnlyCollection<UsageRecord> records, CancellationToken ct)
    {
        var days = records.Select(record => record.Day).Distinct().ToList();
        var clientIds = records.Select(record => record.ClientId).Distinct().ToList();
        var known = (await db.UsageDays
                .Where(daily => days.Contains(daily.Day) && clientIds.Contains(daily.ClientId))
                .ToListAsync(ct))
            .ToDictionary(daily => (daily.Day, daily.ClientId, daily.InboundId));

        foreach (var record in records)
        {
            var key = (record.Day, record.ClientId, record.InboundId);
            if (!known.TryGetValue(key, out var daily))
            {
                daily = new UsageDaily { Day = record.Day, ClientId = record.ClientId, InboundId = record.InboundId };
                known.Add(key, daily);
                db.UsageDays.Add(daily);
            }

            if (!record.Forwarded)
            {
                daily.Refused++;
                continue;
            }

            daily.Calls++;
            daily.DurationMs += record.DurationMs;
            if (record.Method == UsageRecord.ToolsCall)
                daily.ToolCalls++;
            if (record.Outcome == UsageOutcome.UpstreamFailed)
                daily.Errors++;
        }
    }

    private async Task AddUpRefusalsAsync(List<UsageRecord> refusals, CancellationToken ct)
    {
        if (refusals.Count == 0)
            return;

        var minutes = refusals.Select(refusal => Timeline.Floor(refusal.At, UsageRefusal.Precision)).ToList();
        var (first, last) = (minutes.Min(), minutes.Max());
        var known = (await db.UsageRefusals
                .Where(refusal => refusal.Minute >= first && refusal.Minute <= last)
                .ToListAsync(ct))
            .ToDictionary(refusal => (refusal.Minute, refusal.ClientId, refusal.InboundId, refusal.Outcome));

        foreach (var (record, minute) in refusals.Zip(minutes))
        {
            var key = (minute, record.ClientId, record.InboundId, record.Outcome);
            if (!known.TryGetValue(key, out var refusal))
            {
                refusal = new UsageRefusal
                {
                    Minute = minute,
                    ClientId = record.ClientId,
                    InboundId = record.InboundId,
                    Outcome = record.Outcome
                };
                known.Add(key, refusal);
                db.UsageRefusals.Add(refusal);
            }

            refusal.Count++;
        }
    }
}

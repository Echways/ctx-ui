using CtxUi.Core.Metrics;
using CtxUi.Core.Usage;

namespace CtxUi.Panel.Tests;

public class JournalAddressTests
{
    [Fact]
    public void ForPeriod_PreservesFilterFieldsAndTimeBounds()
    {
        var clientId = Guid.NewGuid();
        var inboundId = Guid.NewGuid();
        var from = new DateTimeOffset(2025, 3, 12, 9, 30, 0, TimeSpan.FromHours(2));
        var until = new DateTimeOffset(2025, 3, 12, 10, 45, 0, TimeSpan.FromHours(2));
        var filter = new MetricsFilter(
            ClientId: clientId,
            InboundId: inboundId,
            Tool: "search",
            Method: "POST");

        var expected = new UsageFilter(
            ClientId: clientId,
            InboundId: inboundId,
            From: from,
            Until: until,
            Method: filter.Method,
            Tool: filter.Tool);

        Assert.Equal(JournalAddress.Of(expected), JournalAddress.ForPeriod(filter, from, until));
    }

    [Fact]
    public void ForPeriod_ScopesEmptyFilterByDates()
    {
        var from = new DateTimeOffset(2025, 4, 1, 0, 0, 0, TimeSpan.Zero);
        var until = new DateTimeOffset(2025, 4, 2, 0, 0, 0, TimeSpan.Zero);
        var filter = new MetricsFilter();

        var expected = new UsageFilter(
            From: from,
            Until: until,
            Method: filter.Method,
            Tool: filter.Tool);

        Assert.Equal(JournalAddress.Of(expected), JournalAddress.ForPeriod(filter, from, until));
    }
}

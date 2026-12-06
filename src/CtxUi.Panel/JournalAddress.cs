using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using CtxUi.Core.Usage;

namespace CtxUi.Panel;

public static class JournalAddress
{
    public static string Of(UsageFilter filter)
    {
        var query = new Dictionary<string, string?>
        {
            ["client"] = filter.ClientId?.ToString(),
            ["inbound"] = filter.InboundId?.ToString(),
            ["from"] = filter.From?.ToString("O", CultureInfo.InvariantCulture),
            ["until"] = filter.Until?.ToString("O", CultureInfo.InvariantCulture),
            ["method"] = filter.Method,
            ["tool"] = filter.Tool,
            ["outcome"] = filter.Outcome?.ToString(),
            ["status"] = filter.Status?.ToString(CultureInfo.InvariantCulture),
            ["withoutTool"] = filter.WithoutTool ? "true" : null
        };
        return QueryHelpers.AddQueryString("journal", query.Where(pair => pair.Value is not null));
    }
}

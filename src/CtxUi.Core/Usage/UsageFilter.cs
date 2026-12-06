namespace CtxUi.Core.Usage;

public readonly record struct UsageFilter(
    Guid? ClientId = null,
    Guid? InboundId = null,
    UsageOutcome? Outcome = null,
    DateTimeOffset? From = null,
    DateTimeOffset? Until = null,
    string? Method = null,
    string? Tool = null,
    int? Status = null,
    bool WithoutTool = false);

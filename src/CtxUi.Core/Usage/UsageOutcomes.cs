namespace CtxUi.Core.Usage;

public static class UsageOutcomes
{
    public static bool IsError(UsageOutcome outcome) =>
        outcome is UsageOutcome.UpstreamFailed or UsageOutcome.UpstreamRejected or UsageOutcome.ToolError
            or UsageOutcome.RpcError;

    public static string Text(UsageOutcome outcome)
    {
        return outcome switch
        {
            UsageOutcome.Ok => CoreText.OutcomeOk,
            UsageOutcome.UpstreamRejected => CoreText.OutcomeUpstreamRejected,
            UsageOutcome.UpstreamFailed => CoreText.OutcomeUpstreamFailed,
            UsageOutcome.ClientAborted => CoreText.OutcomeClientAborted,
            UsageOutcome.QuotaExhausted => CoreText.OutcomeQuotaExhausted,
            UsageOutcome.RateLimited => CoreText.OutcomeRateLimited,
            UsageOutcome.ConcurrencyLimited => CoreText.OutcomeConcurrencyLimited,
            UsageOutcome.BodyTooLarge => CoreText.OutcomeBodyTooLarge,
            UsageOutcome.NotJsonRpc => CoreText.OutcomeNotJsonRpc,
            UsageOutcome.ToolSucceeded => CoreText.OutcomeToolSucceeded,
            UsageOutcome.ToolError => CoreText.OutcomeToolError,
            UsageOutcome.RpcError => CoreText.OutcomeRpcError,
            UsageOutcome.ToolUnconfirmed => CoreText.OutcomeToolUnconfirmed,
            _ => outcome.ToString()
        };
    }
}

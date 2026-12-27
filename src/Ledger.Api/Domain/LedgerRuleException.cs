namespace Ledger.Api.Domain;

/// <summary>
/// A request that is well-formed but breaks an accounting rule. The API turns
/// it into 422 with this message, so messages must be safe to show to callers.
/// </summary>
public class LedgerRuleException(string message, IReadOnlyList<string>? problems = null) : Exception(message)
{
    /// <summary>One message per problem, when there can be several (a CSV file).</summary>
    public IReadOnlyList<string>? Problems { get; } = problems;
}

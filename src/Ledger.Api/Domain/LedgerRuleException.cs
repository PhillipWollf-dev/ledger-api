namespace Ledger.Api.Domain;

/// <summary>
/// A request that is well-formed but breaks an accounting rule. The API turns
/// it into 422 with this message, so messages must be safe to show to callers.
/// </summary>
public class LedgerRuleException(string message) : Exception(message);

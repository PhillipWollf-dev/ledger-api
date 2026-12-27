namespace Ledger.Api.Domain;

internal static class Text
{
    /// <summary>Trims a value and checks it's non-empty, not too long, and has no control characters.</summary>
    public static string Clean(string value, string label, int maxLength)
    {
        value = value.Trim();
        if (value.Length == 0 || value.Length > maxLength)
            throw new LedgerRuleException($"{label} must be 1-{maxLength} characters.");
        // PostgreSQL can't store a NUL character, and line breaks don't belong in a one-line label.
        if (value.Any(char.IsControl))
            throw new LedgerRuleException($"{label} can't contain line breaks or control characters.");
        return value;
    }
}

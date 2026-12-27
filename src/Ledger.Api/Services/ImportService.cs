using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Ledger.Api.Auth;
using Ledger.Api.Data;
using Ledger.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Services;

/// <summary>Imports a CSV file of entries, all of it or none of it.</summary>
public class ImportService(LedgerDbContext db, CurrentUser user, TimeProvider clock)
{
    public const int MaxFileBytes = 1_000_000;
    public const int MaxRows = 5_000;
    private const int MaxProblemsShown = 20;
    private static readonly string[] Columns = ["date", "description", "debit", "credit", "amount"];

    public async Task<(Import Import, bool Replayed)> ImportAsync(byte[] file, CancellationToken ct)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(file));
        if (await FindByHashAsync(hash, ct) is { } earlier) return (earlier, true);

        var accountIds = await db.Accounts.ToDictionaryAsync(a => a.Code, a => a.Id, ct);
        var importId = Guid.CreateVersion7();
        var entries = Parse(file, accountIds, importId);

        var import = new Import(importId, user.RequiredId, hash, entries.Count, clock.GetUtcNow());
        db.Imports.Add(import);
        db.JournalEntries.AddRange(entries);
        try
        {
            await db.SaveChangesAsync(ct); // one transaction
        }
        // The same file twice at the same moment.
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            db.ChangeTracker.Clear();
            return ((await FindByHashAsync(hash, ct))!, true);
        }
        return (import, false);
    }

    private Task<Import?> FindByHashAsync(string hash, CancellationToken ct) =>
        db.Imports.AsNoTracking().SingleOrDefaultAsync(i => i.FileHash == hash, ct);

    /// <summary>Reads every row before giving up, so the caller can fix all the mistakes in one go.</summary>
    private List<JournalEntry> Parse(byte[] file, Dictionary<string, Guid> accountIds, Guid importId)
    {
        var now = clock.GetUtcNow();
        var entries = new List<JournalEntry>();
        var problems = new List<string>();

        // Strict UTF-8. The default would quietly turn bytes it can't read into "?" characters.
        using var text = new StreamReader(
            new MemoryStream(file), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true));
        using var csv = new CsvReader(text, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            PrepareHeaderForMatch = args => args.Header.Trim().ToLowerInvariant(),
            TrimOptions = TrimOptions.Trim,
            MissingFieldFound = null, // a short row gives null, which ParseRow reports
        });
        try
        {
            if (!csv.Read() || !csv.ReadHeader())
                throw new LedgerRuleException("The file is empty.");
            var header = csv.HeaderRecord!.Select(h => h.Trim().ToLowerInvariant()).ToList();
            var missing = Columns.Except(header).ToList();
            if (missing.Count > 0)
                throw new LedgerRuleException(
                    $"The first line must name these columns: {string.Join(",", Columns)}. Missing: {string.Join(", ", missing)}.");

            while (csv.Read())
            {
                if (entries.Count + problems.Count >= MaxRows)
                    throw new LedgerRuleException($"A file can have at most {MaxRows} rows. Split it into smaller ones.");
                try
                {
                    entries.Add(ParseRow(csv, accountIds, importId, now));
                }
                catch (LedgerRuleException e)
                {
                    problems.Add($"Line {csv.Parser.RawRow}: {e.Message}");
                }
                catch (BadDataException)
                {
                    problems.Add($"Line {csv.Parser.RawRow}: a quotation mark is in the wrong place.");
                }
            }
        }
        catch (DecoderFallbackException)
        {
            throw new LedgerRuleException("The file isn't UTF-8. In Excel, save it as \"CSV UTF-8 (Comma delimited)\".");
        }
        catch (BadDataException)
        {
            throw new LedgerRuleException("A quotation mark is in the wrong place in the first line.");
        }

        if (problems.Count > 0)
            throw new LedgerRuleException(
                $"Nothing was imported. Lines with problems: {problems.Count}."
                    + (problems.Count > MaxProblemsShown ? $" Here are the first {MaxProblemsShown}." : ""),
                [.. problems.Take(MaxProblemsShown)]);
        if (entries.Count == 0) throw new LedgerRuleException("The file has no rows.");
        return entries;
    }

    private JournalEntry ParseRow(
        CsvReader csv, Dictionary<string, Guid> accountIds, Guid importId, DateTimeOffset now)
    {
        string Field(string column) =>
            csv.GetField(column) is { } value && !string.IsNullOrWhiteSpace(value)
                ? value : throw new LedgerRuleException($"{column} is missing.");
        Guid AccountId(string column) =>
            accountIds.TryGetValue(Field(column), out var id)
                ? id : throw new LedgerRuleException($"{column}: you have no account with that code.");

        // One exact format each. Guessing is dangerous with money: 03/04/2026 is March or
        // April depending on the country, and "1,5" could be read as 15.
        if (!DateOnly.TryParseExact(
                Field("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new LedgerRuleException("date must look like 2026-01-31.");
        if (!decimal.TryParse(
                Field("amount"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            throw new LedgerRuleException("amount must look like 1200.50, with no commas, currency or minus sign.");

        return JournalEntry.Transfer(
            user.RequiredId, date, Field("description"), AccountId("debit"), AccountId("credit"), amount, now,
            importId: importId);
    }
}

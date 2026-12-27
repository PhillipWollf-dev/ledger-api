namespace Ledger.Api.Domain;

/// <summary>One uploaded CSV file. Its entries point back to it.</summary>
public class Import
{
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    /// <summary>
    /// SHA-256 of the file. Unique per user, so a file is its own idempotency key:
    /// uploading it again can't post everything twice.
    /// </summary>
    public string FileHash { get; private set; } = null!;
    public int EntryCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private Import() { } // EF Core creates objects through this.

    public Import(Guid id, Guid userId, string fileHash, int entryCount, DateTimeOffset now)
    {
        Id = id;
        UserId = userId;
        FileHash = fileHash;
        EntryCount = entryCount;
        CreatedAt = now;
    }
}

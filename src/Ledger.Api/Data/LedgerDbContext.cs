using Ledger.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Data;

public class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Account>(account =>
        {
            account.Property(a => a.Id).ValueGeneratedNever();
            account.Property(a => a.Code).HasMaxLength(Account.MaxCodeLength);
            account.Property(a => a.Name).HasMaxLength(Account.MaxNameLength);
            // Stored as text ("Asset"), so reordering the enum can't change old rows.
            account.Property(a => a.Type).HasConversion<string>().HasMaxLength(20);
            account.HasIndex(a => a.Code).IsUnique();
        });

        model.Entity<JournalEntry>(entry =>
        {
            entry.Property(e => e.Id).ValueGeneratedNever();
            entry.Property(e => e.Description).HasMaxLength(JournalEntry.MaxDescriptionLength);
            entry.HasIndex(e => e.Date);
            entry.HasMany(e => e.Lines).WithOne().HasForeignKey(l => l.JournalEntryId);
        });

        model.Entity<JournalLine>(line =>
        {
            line.HasKey(l => new { l.JournalEntryId, l.LineNumber });
            line.Property(l => l.LineNumber).ValueGeneratedNever();
            line.Property(l => l.Side).HasConversion<string>().HasMaxLength(6);
            // numeric is exact. Never use float/double for money: 0.1 + 0.2 != 0.3.
            line.Property(l => l.Amount).HasPrecision(14, 2);
            // Restrict: an account with history can't be deleted.
            line.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);
            line.ToTable(t =>
            {
                t.HasCheckConstraint("CK_JournalLines_Amount_Positive", "\"Amount\" > 0");
                t.HasCheckConstraint("CK_JournalLines_Side", "\"Side\" IN ('Debit', 'Credit')");
            });
        });
    }
}

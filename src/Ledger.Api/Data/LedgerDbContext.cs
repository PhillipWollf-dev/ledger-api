using Ledger.Api.Auth;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Data;

/// <summary>
/// Every query for accounts or entries is limited to the signed-in user by the
/// query filters below. Nobody has to remember a "WHERE UserId = …", and with no
/// user signed in the queries return nothing.
///
/// There is no DbSet for journal lines on purpose: they're only reachable
/// through their entry, which is filtered.
/// </summary>
public class LedgerDbContext(DbContextOptions<LedgerDbContext> options, CurrentUser currentUser)
    : IdentityUserContext<AppUser, Guid>(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();

    // The filters read this property each time a query runs, not once at startup.
    private Guid? CurrentUserId => currentUser.Id;

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model); // Identity's own tables

        model.Entity<Account>(account =>
        {
            account.HasQueryFilter(a => a.UserId == CurrentUserId);
            account.HasOne<AppUser>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Restrict);
            account.Property(a => a.Id).ValueGeneratedNever();
            account.Property(a => a.Code).HasMaxLength(Account.MaxCodeLength);
            account.Property(a => a.Name).HasMaxLength(Account.MaxNameLength);
            // Stored as text ("Asset"), so reordering the enum can't change old rows.
            account.Property(a => a.Type).HasConversion<string>().HasMaxLength(20);
            // Unique per user: everyone can have their own "1000".
            account.HasIndex(a => new { a.UserId, a.Code }).IsUnique();
        });

        model.Entity<JournalEntry>(entry =>
        {
            entry.HasQueryFilter(e => e.UserId == CurrentUserId);
            entry.HasOne<AppUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
            entry.Property(e => e.Id).ValueGeneratedNever();
            entry.Property(e => e.Description).HasMaxLength(JournalEntry.MaxDescriptionLength);
            entry.HasIndex(e => new { e.UserId, e.Date });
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
            line.ToTable("JournalLines", t =>
            {
                t.HasCheckConstraint("CK_JournalLines_Amount_Positive", "\"Amount\" > 0");
                t.HasCheckConstraint("CK_JournalLines_Side", "\"Side\" IN ('Debit', 'Credit')");
            });
        });
    }
}

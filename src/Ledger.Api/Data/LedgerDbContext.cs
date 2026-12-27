using System.Text.Json;
using Ledger.Api.Auth;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Ledger.Api.Data;

/// <summary>
/// Every query for accounts, entries or audit events is limited to the signed-in user by the
/// query filters below. Nobody has to remember a "WHERE UserId = …", and with no
/// user signed in the queries return nothing.
///
/// There is no DbSet for journal lines on purpose: they're only reachable
/// through their entry, which is filtered.
/// </summary>
public class LedgerDbContext(
    DbContextOptions<LedgerDbContext> options, CurrentUser currentUser, TimeProvider clock)
    : IdentityUserContext<AppUser, Guid>(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    // The filters read this property each time a query runs, not once at startup.
    private Guid? CurrentUserId => currentUser.Id;

    // The other SaveChanges overloads all end up in one of these two.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AddAuditEvents();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        AddAuditEvents();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    /// <summary>
    /// Records every change about to be saved. Doing it here means no service can
    /// forget to, and one SaveChanges is one transaction: if the change fails, so
    /// does its audit event.
    /// </summary>
    private void AddAuditEvents()
    {
        var now = clock.GetUtcNow();
        var events = new List<AuditEvent>();

        foreach (var change in ChangeTracker.Entries<Account>())
        {
            var account = change.Entity;
            if (change.State == EntityState.Added)
                events.Add(new(account.UserId, now, AuditAction.AccountCreated, account.Id, null));
            else if (change.State == EntityState.Modified)
            {
                var changes = change.Properties.Where(p => p.IsModified).ToDictionary(
                    p => p.Metadata.Name, p => new { from = p.OriginalValue, to = p.CurrentValue });
                events.Add(new(account.UserId, now, AuditAction.AccountUpdated, account.Id,
                    JsonSerializer.Serialize(changes)));
            }
        }

        foreach (var change in ChangeTracker.Entries<JournalEntry>().Where(c => c.State == EntityState.Added))
        {
            var entry = change.Entity;
            events.Add(new(entry.UserId, now, AuditAction.EntryPosted, entry.Id, null));
            if (entry.ReversesEntryId is { } reversed)
                events.Add(new(entry.UserId, now, AuditAction.EntryReversed, reversed, null));
        }

        AuditEvents.AddRange(events);
    }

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
            // PostgreSQL's built-in xmin column, which it changes on every update of a row.
            account.Property(a => a.Version).IsRowVersion();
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
            entry.Property(e => e.IdempotencyKey).HasMaxLength(JournalEntry.MaxIdempotencyKeyLength);
            entry.HasIndex(e => new { e.UserId, e.IdempotencyKey }).IsUnique();
            // One-to-one, so EF Core also makes ReversesEntryId unique: one reversal per entry.
            entry.HasOne<JournalEntry>().WithOne(e => e.ReversedBy)
                .HasForeignKey<JournalEntry>(e => e.ReversesEntryId).OnDelete(DeleteBehavior.Restrict);
            entry.HasMany(e => e.Lines).WithOne().HasForeignKey(l => l.JournalEntryId);
        });

        model.Entity<AuditEvent>(audit =>
        {
            audit.HasQueryFilter(e => e.UserId == CurrentUserId);
            audit.HasOne<AppUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
            audit.Property(e => e.Action).HasConversion<string>().HasMaxLength(20);
            audit.Property(e => e.Changes).HasColumnType("jsonb");
            audit.HasIndex(e => new { e.UserId, e.EntityId });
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

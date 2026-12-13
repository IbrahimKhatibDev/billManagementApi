using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BillsMinimalApi.Data;

public class AppDbContext : IdentityDbContext<AppUser>
{
    private readonly ICurrentUser _currentUser;
    private readonly ICurrentSpace _currentSpace;

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        ICurrentUser currentUser,
        ICurrentSpace currentSpace)
        : base(options)
    {
        _currentUser = currentUser;
        _currentSpace = currentSpace;
    }

    public DbSet<Space> Spaces => Set<Space>();

    public DbSet<SpaceMember> SpaceMembers => Set<SpaceMember>();

    public DbSet<SpaceInvite> SpaceInvites => Set<SpaceInvite>();

    public DbSet<Bill> Bills => Set<Bill>();

    public DbSet<BillSplit> BillSplits => Set<BillSplit>();

    public DbSet<BillSeries> BillSeries => Set<BillSeries>();

    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<ExpenseSplit> ExpenseSplits => Set<ExpenseSplit>();

    public DbSet<Settlement> Settlements => Set<Settlement>();

    public DbSet<ReceiptPhoto> ReceiptPhotos => Set<ReceiptPhoto>();

    public DbSet<PendingPhotoDeletion> PendingPhotoDeletions => Set<PendingPhotoDeletion>();

    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();

    public DbSet<BankRow> BankRows => Set<BankRow>();

    public DbSet<UserSubscription> UserSubscriptions => Set<UserSubscription>();

    public DbSet<ProcessedStripeEvent> ProcessedStripeEvents => Set<ProcessedStripeEvent>();

    public DbSet<ReceiptScanUsage> ReceiptScanUsages => Set<ReceiptScanUsage>();

    // Last line of defence for the Npgsql "timestamp with time zone" rule — see
    // UtcDateTime for what the rule is and why Unspecified is re-stamped rather
    // than converted. The mappers normalise on the way in, so by the time an
    // entity reaches here it is usually already UTC; this catches anything that
    // reaches the DbContext by another route (the seeder, or a future call site).
    //
    // Reading back always re-stamps Kind=Utc: Npgsql hands us Kind=Local for
    // timestamptz columns, which would otherwise serialise with the host's
    // offset instead of Z.
    private static readonly ValueConverter<DateTime, DateTime> UtcConverter = new(
        v => UtcDateTime.Normalize(v),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private static readonly ValueConverter<DateTime?, DateTime?> NullableUtcConverter = new(
        v => UtcDateTime.Normalize(v),
        v => v.HasValue ? (DateTime?)DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : null);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Builds the Identity tables. Not optional, and easy to drop when this
        // override already existed for something else.
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<AppUser>()
            .Property(u => u.DisplayName)
            .IsRequired()
            .HasMaxLength(SpaceLimits.MaxDisplayNameLength);

        var space = modelBuilder.Entity<Space>();

        space.Property(s => s.Name)
            .IsRequired()
            .HasMaxLength(SpaceLimits.MaxNameLength);

        space.Property(s => s.PersonalOwnerId)
            .HasMaxLength(450);

        space.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.PersonalOwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        space.HasIndex(s => s.PersonalOwnerId)
            .IsUnique()
            .HasFilter("\"PersonalOwnerId\" IS NOT NULL");

        space.Property(s => s.Version)
            .IsConcurrencyToken();

        space.Property(s => s.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        space.Property(s => s.UpdateTime).HasConversion(NullableUtcConverter);

        var member = modelBuilder.Entity<SpaceMember>();

        member.HasKey(m => new { m.SpaceId, m.UserId });

        member.Property(m => m.UserId)
            .IsRequired()
            .HasMaxLength(450);

        member.HasOne<Space>()
            .WithMany()
            .HasForeignKey(m => m.SpaceId)
            .OnDelete(DeleteBehavior.Cascade);

        member.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(m => m.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        member.Property(m => m.JoinedAt)
            .IsRequired()
            .HasConversion(UtcConverter);

        var invite = modelBuilder.Entity<SpaceInvite>();

        invite.HasOne<Space>()
            .WithMany()
            .HasForeignKey(i => i.SpaceId)
            .OnDelete(DeleteBehavior.Cascade);

        invite.Property(i => i.TokenHash)
            .IsRequired()
            .HasMaxLength(64)
            .IsFixedLength();

        invite.HasIndex(i => i.TokenHash)
            .IsUnique();

        invite.Property(i => i.CreatedByUserId)
            .IsRequired()
            .HasMaxLength(450);

        invite.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(i => i.CreatedByUserId)
            .OnDelete(DeleteBehavior.Cascade);

        invite.Property(i => i.UsedByUserId)
            .HasMaxLength(450);

        invite.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(i => i.UsedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        invite.Property(i => i.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        invite.Property(i => i.ExpiresAt)
            .IsRequired()
            .HasConversion(UtcConverter);

        invite.Property(i => i.UsedAt).HasConversion(NullableUtcConverter);
        invite.Property(i => i.CancelledAt).HasConversion(NullableUtcConverter);

        var bill = modelBuilder.Entity<Bill>();

        bill.Property(b => b.PaymentDue)
            .HasColumnType("decimal(18,2)");

        bill.Property(b => b.PayeeName)
            .IsRequired()
            .HasMaxLength(255);

        bill.Property(b => b.Version)
            .IsConcurrencyToken();

        bill.Property(b => b.CreateTime)
            .IsRequired();

        bill.HasOne<Space>()
            .WithMany()
            .HasForeignKey(b => b.SpaceId)
            .OnDelete(DeleteBehavior.Cascade);

        bill.Property(b => b.PaidByUserId)
            .HasMaxLength(450);

        bill.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(b => b.PaidByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // SpaceId leads because every query has an equality predicate on it —
        // the global filter below guarantees that — so it is the most selective
        // column available and the only one always present. Paid next because
        // every status filter tests it, then DueDate, which serves both the
        // from/to window and the ORDER BY once the first two are narrowed.
        // "Overdue for this space" — SpaceId = x AND Paid = false AND DueDate <
        // today — is then equality, equality, range: exactly the shape a
        // composite index handles well.
        bill.HasIndex(b => new { b.SpaceId, b.Paid, b.DueDate });

        // SPACE SCOPING
        //
        // The one line that makes "space A cannot see space B's bills" a
        // property of the model rather than something every endpoint has to
        // remember. EF appends it to every query against Bills — including
        // CountAsync, the GroupBy in BillSummaryBuilder, and FindAsync in the
        // id routes — so a new endpoint is scoped before it is written.
        //
        // Evaluated per query, not once at startup: the expression closes over
        // the injected service, and EF re-reads the property each time it
        // compiles the query's parameters.
        //
        // When no space has been resolved, Id is 0 (no Space row has Id 0), so
        // the comparison fails closed and matches nothing.
        bill.HasQueryFilter(b => b.SpaceId == _currentSpace.Id);

        bill.Property(b => b.DueDate).HasConversion(UtcConverter);
        bill.Property(b => b.CreateTime).HasConversion(UtcConverter);
        bill.Property(b => b.UpdateTime).HasConversion(NullableUtcConverter);

        // The name, not the number: reordering or extending SpendingCategory must
        // never re-file a stored row. 32 is comfortably past the longest name.
        bill.Property(b => b.Category)
            .HasConversion<string>()
            .HasMaxLength(32);

        // A bill's series. SetNull rather than Restrict: the app never deletes
        // a series, but deleting a user cascades to both tables in one
        // statement, and an immediate RESTRICT check could refuse that partway.
        bill.HasOne(b => b.Series)
            .WithMany()
            .HasForeignKey(b => b.SeriesId)
            .OnDelete(DeleteBehavior.SetNull);

        // One bill per series per date: the backstop that makes two catch-ups at
        // once harmless. NULLs are distinct in a Postgres unique index, so
        // one-off bills are unaffected. The name is what PUT matches to answer a
        // date clash with its own 409.
        bill.HasIndex(b => new { b.SeriesId, b.DueDate })
            .IsUnique()
            .HasDatabaseName("IX_Bills_SeriesId_DueDate");

        var series = modelBuilder.Entity<BillSeries>();

        // The constraint and the cascade, with no navigation — as for Bill.
        series.HasOne<Space>()
            .WithMany()
            .HasForeignKey(s => s.SpaceId)
            .OnDelete(DeleteBehavior.Cascade);

        series.Property(s => s.PaidByUserId)
            .HasMaxLength(450);

        series.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.PaidByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // The name, not the number, as for categories.
        series.Property(s => s.Unit)
            .HasConversion<string>()
            .HasMaxLength(8);

        series.Property(s => s.Version)
            .IsConcurrencyToken();

        series.Property(s => s.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        series.Property(s => s.UpdateTime).HasConversion(NullableUtcConverter);
        series.Property(s => s.LastDueDate).HasConversion(UtcConverter);
        series.Property(s => s.AutoPaidThrough).HasConversion(UtcConverter);

        // Catch-up's first question on every read: "any series in this space not stopped?"
        series.HasIndex(s => new { s.SpaceId, s.Stopped });

        series.ToTable(table =>
        {
            table.HasCheckConstraint(
                "CK_BillSeries_Every",
                "(\"Unit\" = 'Week' AND \"Every\" BETWEEN 1 AND 4) OR (\"Unit\" = 'Month' AND \"Every\" BETWEEN 1 AND 12)");
            table.HasCheckConstraint("CK_BillSeries_AnchorDay", "\"AnchorDay\" BETWEEN 1 AND 31");
        });

        // The same fail-closed space rule as Bills — see the comment there.
        series.HasQueryFilter(s => s.SpaceId == _currentSpace.Id);

        var expense = modelBuilder.Entity<Expense>();

        expense.Property(e => e.Merchant)
            .IsRequired()
            .HasMaxLength(255);

        expense.Property(e => e.Total)
            .HasColumnType("decimal(18,2)");

        expense.Property(e => e.Category)
            .HasConversion<string>()
            .HasMaxLength(32);

        expense.Property(e => e.Version)
            .IsConcurrencyToken();

        expense.Property(e => e.CreateTime)
            .IsRequired();

        // Same constraint-and-cascade relationship Bill has, for the same reason:
        // the constraint, not a navigation anybody loads.
        expense.HasOne<Space>()
            .WithMany()
            .HasForeignKey(e => e.SpaceId)
            .OnDelete(DeleteBehavior.Cascade);

        expense.Property(e => e.PaidByUserId)
            .IsRequired()
            .HasMaxLength(450);

        expense.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(e => e.PaidByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // Deleting a bill deletes the spending it recorded — at the database, so
        // it holds however the bill is deleted.
        expense.HasOne(e => e.Bill)
            .WithMany()
            .HasForeignKey(e => e.BillId)
            .OnDelete(DeleteBehavior.Cascade);

        // At most one expense per bill. NULLs are distinct in a Postgres unique
        // index, so every purchase (BillId null) is unaffected.
        expense.HasIndex(e => e.BillId)
            .IsUnique();

        // Every list and summary query is "this space, this month".
        expense.HasIndex(e => new { e.SpaceId, e.Date });

        // The same fail-closed space rule as Bills — see the comment there.
        expense.HasQueryFilter(e => e.SpaceId == _currentSpace.Id);

        expense.Property(e => e.Date).HasConversion(UtcConverter);
        expense.Property(e => e.CreateTime).HasConversion(UtcConverter);
        expense.Property(e => e.UpdateTime).HasConversion(NullableUtcConverter);

        expense.OwnsMany(e => e.Items, item =>
        {
            item.ToTable("ExpenseItems");
            item.WithOwner().HasForeignKey("ExpenseId");
            item.HasKey(i => i.Id);

            item.Property(i => i.Name)
                .IsRequired()
                .HasMaxLength(255);

            item.Property(i => i.Amount)
                .HasColumnType("decimal(18,2)");
        });

        var photo = modelBuilder.Entity<ReceiptPhoto>();

        photo.Property(p => p.ContentType)
            .IsRequired()
            .HasMaxLength(32);

        photo.Property(p => p.StorageKey)
            .IsRequired()
            .HasMaxLength(200);

        photo.HasIndex(p => p.StorageKey)
            .IsUnique();

        photo.Property(p => p.SizeBytes)
            .IsRequired();

        photo.Property(p => p.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        // The constraint and the cascade, with no navigation — as for Expense.
        photo.HasOne<Space>()
            .WithMany()
            .HasForeignKey(p => p.SpaceId)
            .OnDelete(DeleteBehavior.Cascade);

        photo.Property(p => p.UploadedByUserId)
            .HasMaxLength(450);

        photo.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(p => p.UploadedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        photo.HasIndex(p => new { p.UploadedByUserId, p.SpaceId })
            .HasDatabaseName("IX_ReceiptPhotos_UploadedByUserId_SpaceId");

        // No navigation here either, and that is the point of the separate
        // entity: there is no Expense.Photos for an Include to drag extra
        // columns through. Deleting an expense deletes its photos at the
        // database, so it holds however the expense is deleted — including
        // through its bill.
        photo.HasOne<Expense>()
            .WithMany()
            .HasForeignKey(p => p.ExpenseId)
            .OnDelete(DeleteBehavior.Cascade);

        // Also the index every "this expense's photos" lookup uses.
        photo.HasIndex(p => new { p.ExpenseId, p.Position })
            .IsUnique();

        photo.ToTable(table =>
        {
            table.HasCheckConstraint("CK_ReceiptPhotos_Position", "\"Position\" BETWEEN 1 AND 4");
            table.HasCheckConstraint("CK_ReceiptPhotos_SizeBytes", "\"SizeBytes\" > 0");
        });

        // The same fail-closed space rule as Bills — see the comment there.
        photo.HasQueryFilter(p => p.SpaceId == _currentSpace.Id);

        var pendingDeletion = modelBuilder.Entity<PendingPhotoDeletion>();

        pendingDeletion.Property(d => d.StorageKey)
            .IsRequired()
            .HasMaxLength(200);

        pendingDeletion.Property(d => d.EnqueuedAt)
            .IsRequired()
            .HasConversion(UtcConverter);

        pendingDeletion.Property(d => d.NextAttemptAt)
            .IsRequired()
            .HasConversion(UtcConverter);

        pendingDeletion.Property(d => d.Attempts)
            .IsRequired()
            .HasDefaultValue(0);

        // Outbox rows are global to the storage backend, never space-scoped.
        pendingDeletion.HasIndex(d => new { d.NextAttemptAt, d.Id })
            .HasDatabaseName("IX_PendingPhotoDeletions_NextAttemptAt");

        var account = modelBuilder.Entity<BankAccount>();

        account.Property(a => a.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        // The constraint and the cascade, with no navigation — as for Bill.
        account.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(a => a.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // Unique per owner ignoring case: an index on lower("Name") that EF
        // cannot express, so the AddBankImport migration makes it in SQL.
        account.Property(a => a.Name)
            .IsRequired()
            .HasMaxLength(ImportLimits.MaxNameLength);

        // The name, not the number, as for categories.
        account.Property(a => a.Kind)
            .HasConversion<string>()
            .HasMaxLength(16);

        account.Property(a => a.Layout)
            .HasColumnType("jsonb");

        account.Property(a => a.Version)
            .IsConcurrencyToken();

        account.Property(a => a.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        account.Property(a => a.UpdateTime).HasConversion(NullableUtcConverter);

        // The same fail-closed ownership rule as Bills — see the comment there.
        account.HasQueryFilter(a => a.OwnerId == _currentUser.Id);

        var bankRow = modelBuilder.Entity<BankRow>();

        bankRow.Property(r => r.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        bankRow.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(r => r.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deleting an account deletes its rows, at the database.
        bankRow.HasOne<BankAccount>()
            .WithMany()
            .HasForeignKey(r => r.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deleting an expense or a bill leaves the row, so it stays imported.
        bankRow.HasOne(r => r.Expense)
            .WithMany()
            .HasForeignKey(r => r.ExpenseId)
            .OnDelete(DeleteBehavior.SetNull);

        bankRow.HasOne<Bill>()
            .WithMany()
            .HasForeignKey(r => r.BillId)
            .OnDelete(DeleteBehavior.SetNull);

        bankRow.Property(r => r.Amount)
            .HasColumnType("numeric(12,2)");

        bankRow.Property(r => r.Description)
            .IsRequired()
            .HasMaxLength(ImportLimits.MaxDescriptionLength);

        bankRow.Property(r => r.Key)
            .IsRequired()
            .HasMaxLength(60);

        bankRow.Property(r => r.Fingerprint)
            .IsRequired()
            .HasMaxLength(64)
            .IsFixedLength();

        bankRow.Property(r => r.Outcome)
            .HasConversion<string>()
            .HasMaxLength(16);

        bankRow.Property(r => r.Date).HasConversion(UtcConverter);

        bankRow.Property(r => r.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        // A row is imported once per account. The name is what the import
        // matches to answer a clash with its own 409.
        bankRow.HasIndex(r => new { r.AccountId, r.Fingerprint })
            .IsUnique()
            .HasDatabaseName("IX_BankRows_AccountId_Fingerprint");

        // Learning looks rows up by key across all of the owner's accounts.
        bankRow.HasIndex(r => new { r.OwnerId, r.Key });

        // The same fail-closed ownership rule as Bills — see the comment there.
        bankRow.HasQueryFilter(r => r.OwnerId == _currentUser.Id);

        var expenseSplit = modelBuilder.Entity<ExpenseSplit>();

        expenseSplit.HasKey(s => new { s.ExpenseId, s.UserId });

        expenseSplit.Property(s => s.UserId)
            .IsRequired()
            .HasMaxLength(450);

        expenseSplit.HasOne<Expense>()
            .WithMany()
            .HasForeignKey(s => s.ExpenseId)
            .OnDelete(DeleteBehavior.Cascade);

        expenseSplit.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        expenseSplit.HasIndex(s => s.UserId);

        var billSplit = modelBuilder.Entity<BillSplit>();

        billSplit.HasKey(s => new { s.BillId, s.UserId });

        billSplit.Property(s => s.UserId)
            .IsRequired()
            .HasMaxLength(450);

        billSplit.HasOne<Bill>()
            .WithMany()
            .HasForeignKey(s => s.BillId)
            .OnDelete(DeleteBehavior.Cascade);

        billSplit.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        billSplit.HasIndex(s => s.UserId);

        var settlement = modelBuilder.Entity<Settlement>();

        settlement.HasOne<Space>()
            .WithMany()
            .HasForeignKey(s => s.SpaceId)
            .OnDelete(DeleteBehavior.Cascade);

        settlement.Property(s => s.FromUserId)
            .IsRequired()
            .HasMaxLength(450);

        settlement.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.FromUserId)
            .OnDelete(DeleteBehavior.Restrict);

        settlement.Property(s => s.ToUserId)
            .IsRequired()
            .HasMaxLength(450);

        settlement.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.ToUserId)
            .OnDelete(DeleteBehavior.Restrict);

        settlement.Property(s => s.Amount)
            .HasColumnType("decimal(18,2)");

        settlement.Property(s => s.Date)
            .IsRequired()
            .HasConversion(UtcConverter);

        settlement.Property(s => s.Note)
            .HasMaxLength(SpaceLimits.MaxSettlementNoteLength);

        settlement.Property(s => s.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        settlement.HasIndex(s => new { s.SpaceId, s.Date });

        settlement.ToTable(table =>
        {
            table.HasCheckConstraint("CK_Settlements_Amount", "\"Amount\" > 0");
            table.HasCheckConstraint("CK_Settlements_DistinctUsers", "\"FromUserId\" <> \"ToUserId\"");
        });

        // The same fail-closed space rule as Bills — see the comment there.
        settlement.HasQueryFilter(s => s.SpaceId == _currentSpace.Id);

        var subscription = modelBuilder.Entity<UserSubscription>();

        subscription.HasKey(s => s.UserId);

        subscription.Property(s => s.UserId)
            .IsRequired()
            .HasMaxLength(450);

        subscription.HasOne<AppUser>()
            .WithOne()
            .HasForeignKey<UserSubscription>(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        subscription.Property(s => s.StripeCustomerId)
            .HasMaxLength(255);

        subscription.HasIndex(s => s.StripeCustomerId)
            .IsUnique()
            .HasFilter("\"StripeCustomerId\" IS NOT NULL")
            .HasDatabaseName("IX_UserSubscriptions_StripeCustomerId");

        subscription.Property(s => s.StripeSubscriptionId)
            .HasMaxLength(255);

        subscription.HasIndex(s => s.StripeSubscriptionId)
            .IsUnique()
            .HasFilter("\"StripeSubscriptionId\" IS NOT NULL")
            .HasDatabaseName("IX_UserSubscriptions_StripeSubscriptionId");

        subscription.Property(s => s.StripePriceId)
            .HasMaxLength(255);

        subscription.Property(s => s.Status)
            .IsRequired()
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(SubscriptionStatus.None);

        subscription.Property(s => s.CancelAtPeriodEnd)
            .IsRequired()
            .HasDefaultValue(false);

        subscription.Property(s => s.CurrentPeriodStart).HasConversion(NullableUtcConverter);
        subscription.Property(s => s.CurrentPeriodEnd).HasConversion(NullableUtcConverter);
        subscription.Property(s => s.LastStripeEventCreated).HasConversion(NullableUtcConverter);
        subscription.Property(s => s.UpdatedAt)
            .IsRequired()
            .HasConversion(UtcConverter);

        var stripeEvent = modelBuilder.Entity<ProcessedStripeEvent>();

        stripeEvent.HasKey(e => e.EventId);

        stripeEvent.Property(e => e.EventId)
            .IsRequired()
            .HasMaxLength(255);

        stripeEvent.Property(e => e.EventType)
            .IsRequired()
            .HasMaxLength(100);

        stripeEvent.Property(e => e.ProcessedAt)
            .IsRequired()
            .HasConversion(UtcConverter);

        var scanUsage = modelBuilder.Entity<ReceiptScanUsage>();

        scanUsage.HasKey(u => new { u.UserId, u.YearMonth });

        scanUsage.Property(u => u.UserId)
            .IsRequired()
            .HasMaxLength(450);

        scanUsage.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(u => u.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        scanUsage.Property(u => u.YearMonth)
            .IsRequired()
            .HasMaxLength(7)
            .IsFixedLength();

        scanUsage.Property(u => u.ScanCount)
            .IsRequired();

        scanUsage.Property(u => u.UpdatedAt)
            .IsRequired()
            .HasConversion(UtcConverter);

        scanUsage.ToTable(table =>
            table.HasCheckConstraint("CK_ReceiptScanUsages_ScanCount", "\"ScanCount\" >= 0"));
    }

    // Every endpoint calls SaveChangesAsync, so overriding only the synchronous
    // SaveChanges() meant the audit fields were never stamped in practice. These
    // two overloads are the roots that all other SaveChanges/SaveChangesAsync
    // overloads funnel through.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampAuditFields();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        StampAuditFields();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampAuditFields()
    {
        var now = DateTime.UtcNow;

        // IOwnedRecord covers personal-only tables (BankAccount, BankRow).
        foreach (var entry in ChangeTracker.Entries<IOwnedRecord>())
        {
            var audited = entry.Entity as IAuditedRecord;

            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreateTime = now;

                // Version is server-owned: a new row always starts at 1,
                // whatever the client sent.
                if (audited is not null)
                {
                    audited.Version = 1;
                }

                if (_currentUser.Id is { } ownerId)
                {
                    entry.Entity.OwnerId = ownerId;
                }

                if (string.IsNullOrEmpty(entry.Entity.OwnerId))
                {
                    throw new InvalidOperationException(
                        $"Cannot insert a {entry.Entity.GetType().Name} with no OwnerId: there is no "
                        + "authenticated user on this request and none was assigned explicitly.");
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                if (audited is not null)
                {
                    audited.UpdateTime = now;
                }

                // Ownership is immutable. Named by string because the entry is
                // typed as the interface, and EF resolves the property on the
                // real entity type either way.
                entry.Property(nameof(IOwnedRecord.OwnerId)).IsModified = false;
            }
        }

        // ISpaceRecord covers space-scoped tables (Bill, BillSeries, Expense,
        // ReceiptPhoto, Settlement). Unlike IOwnedRecord.OwnerId, SpaceId is NOT marked
        // immutable on Modified so items can be explicitly moved between spaces.
        foreach (var entry in ChangeTracker.Entries<ISpaceRecord>())
        {
            var audited = entry.Entity as ISpaceAuditedRecord;

            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreateTime = now;

                if (audited is not null)
                {
                    audited.Version = 1;
                }

                if (entry.Entity.SpaceId == 0 && _currentSpace.Id > 0)
                {
                    entry.Entity.SpaceId = _currentSpace.Id;
                }

                if (entry.Entity.SpaceId <= 0)
                {
                    throw new InvalidOperationException(
                        $"Cannot insert a {entry.Entity.GetType().Name} with no SpaceId: there is no "
                        + "resolved space on this request and none was assigned explicitly.");
                }
            }
            else if (entry.State == EntityState.Modified && audited is not null)
            {
                audited.UpdateTime = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<Space>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.CreateTime == default)
                {
                    entry.Entity.CreateTime = now;
                }

                if (entry.Entity.Version == 0)
                {
                    entry.Entity.Version = 1;
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdateTime = now;
            }
        }
    }
}

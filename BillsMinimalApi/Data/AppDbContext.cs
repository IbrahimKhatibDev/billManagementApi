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

    public AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
        : base(options)
    {
        _currentUser = currentUser;
    }

    public DbSet<Bill> Bills => Set<Bill>();

    public DbSet<BillSeries> BillSeries => Set<BillSeries>();

    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<ReceiptPhoto> ReceiptPhotos => Set<ReceiptPhoto>();

    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();

    public DbSet<BankRow> BankRows => Set<BankRow>();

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

        // 450 is Identity's own key length — the ceiling that lets a string key
        // be indexed under the row-size limits of the providers Identity
        // supports. Matching it keeps the foreign key's types identical on both
        // sides.
        bill.Property(b => b.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        // No navigation property in either direction: nothing in this app ever
        // loads a user through a bill or a bill through a user, and an unused
        // Bill.Owner is one more thing a careless Include could drag over the
        // wire. The relationship exists for the constraint and the cascade.
        bill.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(b => b.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // OwnerId leads because every query has an equality predicate on it —
        // the global filter below guarantees that — so it is the most selective
        // column available and the only one always present. Paid next because
        // every status filter tests it, then DueDate, which serves both the
        // from/to window and the ORDER BY once the first two are narrowed.
        // "Overdue for this user" — OwnerId = x AND Paid = false AND DueDate <
        // today — is then equality, equality, range: exactly the shape a
        // composite index handles well.
        bill.HasIndex(b => new { b.OwnerId, b.Paid, b.DueDate });

        // OWNERSHIP
        //
        // The one line that makes "user A cannot see user B's bills" a property
        // of the model rather than something every endpoint has to remember. EF
        // appends it to every query against Bills — including the ones inside
        // CountAsync, the GroupBy in BillSummaryBuilder, and the FindAsync in
        // the id routes — so a new endpoint is scoped before it is written.
        //
        // Evaluated per query, not once at startup: the expression closes over
        // the injected service, and EF re-reads the property each time it
        // compiles the query's parameters. Capturing _currentUser.Id into a
        // field here would freeze the first request's user into the model.
        //
        // An anonymous request leaves Id null, and OwnerId is non-nullable, so
        // the comparison matches nothing. Failing closed is the point: the
        // fallback authorization policy should have rejected the request long
        // before it reached here, and if it ever does not, the answer is an
        // empty set rather than everybody's data.
        bill.HasQueryFilter(b => b.OwnerId == _currentUser.Id);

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

        series.Property(s => s.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        // The constraint and the cascade, with no navigation — as for Bill.
        series.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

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

        // Catch-up's first question on every read: "any series of mine not stopped?"
        series.HasIndex(s => new { s.OwnerId, s.Stopped });

        series.ToTable(table =>
        {
            table.HasCheckConstraint(
                "CK_BillSeries_Every",
                "(\"Unit\" = 'Week' AND \"Every\" BETWEEN 1 AND 4) OR (\"Unit\" = 'Month' AND \"Every\" BETWEEN 1 AND 12)");
            table.HasCheckConstraint("CK_BillSeries_AnchorDay", "\"AnchorDay\" BETWEEN 1 AND 31");
        });

        // The same fail-closed ownership rule as Bills — see the comment there.
        series.HasQueryFilter(s => s.OwnerId == _currentUser.Id);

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

        expense.Property(e => e.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        // Same constraint-and-cascade relationship Bill has, for the same reason:
        // the constraint, not a navigation anybody loads.
        expense.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(e => e.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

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

        // Every list and summary query is "this user, this month".
        expense.HasIndex(e => new { e.OwnerId, e.Date });

        // The same fail-closed ownership rule as Bills — see the comment there.
        expense.HasQueryFilter(e => e.OwnerId == _currentUser.Id);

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

        photo.Property(p => p.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        photo.Property(p => p.ContentType)
            .IsRequired()
            .HasMaxLength(32);

        // byte[] maps to bytea.
        photo.Property(p => p.Bytes)
            .IsRequired();

        photo.Property(p => p.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        // The constraint and the cascade, with no navigation — as for Expense.
        photo.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(p => p.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // No navigation here either, and that is the point of the separate
        // entity: there is no Expense.Photos for an Include to drag image
        // bytes through. Deleting an expense deletes its photos at the
        // database, so it holds however the expense is deleted — including
        // through its bill.
        photo.HasOne<Expense>()
            .WithMany()
            .HasForeignKey(p => p.ExpenseId)
            .OnDelete(DeleteBehavior.Cascade);

        // Also the index every "this expense's photos" lookup uses.
        photo.HasIndex(p => new { p.ExpenseId, p.Position })
            .IsUnique();

        photo.ToTable(table => table.HasCheckConstraint(
            "CK_ReceiptPhotos_Position", "\"Position\" BETWEEN 1 AND 4"));

        // The same fail-closed ownership rule as Bills — see the comment there.
        photo.HasQueryFilter(p => p.OwnerId == _currentUser.Id);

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

        // IOwnedRecord rather than Bill: expenses, series and receipt photos carry the
        // same server-owned columns and need exactly the same rules, and one
        // loop is one rule. The rows that can be edited are IAuditedRecord as
        // well, and get a version and an update time on top.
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

                // Ownership comes from the token, not the request body. The
                // seeder runs with no current user and assigns OwnerId itself,
                // which is why this assigns rather than overwrites
                // unconditionally — but a row with neither is a bug worth
                // failing on rather than a row the query filter would then hide
                // from everybody, including whoever created it.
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
    }
}

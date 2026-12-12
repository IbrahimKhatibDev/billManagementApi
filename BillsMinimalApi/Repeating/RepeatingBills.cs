using System.Linq.Expressions;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Spaces;
using BillsMinimalApi.Spending;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Repeating;

/// <summary>
/// How a bill series starts, changes and — through catch-up — makes its bills.
/// <see cref="Start"/> and <see cref="Change"/> are pure rules, so they are unit
/// tested and the routes apply them; <see cref="CatchUpAsync"/> is the one part
/// that works through the database.
/// </summary>
public static class RepeatingBills
{
    /// <summary>
    /// A new series starting from <paramref name="bill"/>: anchored on its day,
    /// having reached its date. Autopay covers bills due from today on — a bill
    /// already late when the series starts stays for you to tick off.
    /// </summary>
    public static BillSeries Start(
        Bill bill,
        RepeatSchedule schedule,
        bool paysItself,
        DateTime today,
        string? paidByUserId = null) => new()
    {
        Unit = schedule.Unit,
        Every = schedule.Every,
        AnchorDay = bill.DueDate.Day,
        LastDueDate = bill.DueDate.Date,
        PaysItself = paysItself,
        PaidByUserId = paysItself ? paidByUserId : null,
        AutoPaidThrough = today.Date.AddDays(-1),
    };

    /// <summary>
    /// Applies a new schedule and Pays itself to <paramref name="series"/>. Both
    /// take effect from the next bill made; a bill that exists keeps its date.
    /// </summary>
    public static void Change(
        BillSeries series,
        RepeatSchedule schedule,
        bool paysItself,
        DateTime today,
        string? paidByUserId = null)
    {
        // Weeks have no day of the month, so a series moving to months takes
        // the day it has reached. Any other change keeps the day it had.
        if (series.Unit == RepeatUnit.Week && schedule.Unit == RepeatUnit.Month)
        {
            series.AnchorDay = series.LastDueDate.Day;
        }

        series.Unit = schedule.Unit;
        series.Every = schedule.Every;

        // Switched on now, it covers bills due from today on; bills already
        // late stay for you to tick off.
        if (paysItself && !series.PaysItself)
        {
            series.AutoPaidThrough = today.Date.AddDays(-1);
            series.PaidByUserId = paidByUserId;
        }
        else if (paysItself)
        {
            if (!string.IsNullOrEmpty(paidByUserId))
            {
                series.PaidByUserId = paidByUserId;
            }
        }
        else
        {
            series.PaidByUserId = null;
        }

        series.PaysItself = paysItself;
    }

    /// <summary>
    /// Brings every series of <paramref name="spaceId"/> up to date for
    /// <paramref name="today"/>: autopay first, then every bill whose date has
    /// come and the next one after today. Saves its own work, in one
    /// transaction under a per-space lock. When it succeeds it leaves the change
    /// tracker empty; when it throws, the tracker still holds what it was
    /// working on.
    /// </summary>
    public static async Task CatchUpAsync(
        AppDbContext db,
        long spaceId,
        DateTime today,
        CancellationToken cancellationToken = default)
    {
        today = today.Date;

        // Most reads find nothing to do, and this one query is all they cost.
        // IgnoreQueryFilters + explicit SpaceId lets catch-up run for any space
        // the caller belongs to (including cross-space bank import reads).
        if (!await db.BillSeries
            .IgnoreQueryFilters()
            .Where(s => s.SpaceId == spaceId)
            .AnyAsync(NeedsCatchUp(today), cancellationToken))
        {
            return;
        }

        // The configured retrying strategy refuses a transaction it did not
        // start. Running the whole unit through it means a transient failure
        // replays it from the top — hence the clear at the start of each try.
        var strategy = db.Database.CreateExecutionStrategy();
        var lockKey = FormattableString.Invariant($"space:{spaceId}");

        await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();

            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // One catch-up per space at a time. The dashboard sends several reads
            // at once: the first does the work, and the rest wait here and then
            // find nothing left. Released when the transaction ends.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                ct);

            var due = await db.BillSeries
                .IgnoreQueryFilters()
                .Where(s => s.SpaceId == spaceId)
                .Where(NeedsCatchUp(today))
                .ToListAsync(ct);

            var pendingBillSplits = new List<(Bill Bill, List<string> Splits)>();
            var pendingExpenseSplits = new List<PendingExpenseSplits>();

            foreach (var series in due)
            {
                await CatchUpSeriesAsync(db, series, today, pendingBillSplits, pendingExpenseSplits, ct);
            }

            await db.SaveChangesAsync(ct);

            if (pendingBillSplits.Count > 0 || pendingExpenseSplits.Count > 0)
            {
                foreach (var (bill, splits) in pendingBillSplits)
                {
                    SplitRules.AddBillSplits(db, bill.Id, splits);
                }

                foreach (var pending in pendingExpenseSplits)
                {
                    SplitRules.AddExpenseSplits(db, pending.Expense.Id, pending.UserIds);
                }

                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }, cancellationToken);

        db.ChangeTracker.Clear();
    }

    private static Expression<Func<BillSeries, bool>> NeedsCatchUp(DateTime today) =>
        s => !s.Stopped && (s.LastDueDate <= today || (s.PaysItself && s.AutoPaidThrough < today));

    private static async Task CatchUpSeriesAsync(
        AppDbContext db,
        BillSeries series,
        DateTime today,
        List<(Bill Bill, List<string> Splits)> pendingBillSplits,
        List<PendingExpenseSplits> pendingExpenseSplits,
        CancellationToken cancellationToken)
    {
        var bills = await db.Bills
            .IgnoreQueryFilters()
            .Where(b => b.SpaceId == series.SpaceId && b.SeriesId == series.Id)
            .ToListAsync(cancellationToken);

        var splitsByBillId = await SplitRules.LoadBillSplitsAsync(
            db, bills.Select(b => b.Id).ToList(), cancellationToken);

        if (series.PaysItself)
        {
            // Each bill at most once: the first catch-up on or after its date.
            // AutoPaidThrough is what keeps a bill you un-paid unpaid.
            foreach (var bill in bills.Where(b => !b.Paid && b.DueDate > series.AutoPaidThrough && b.DueDate <= today))
            {
                bill.Paid = true;
                bill.PaidByUserId = series.PaidByUserId;
                bill.Version++;

                var billSplits = splitsByBillId.GetValueOrDefault(bill.Id) ?? new List<string>();

                // Spent on the day the bank paid it, not the day the app was opened.
                var pending = await BillSpending.ReconcileAsync(db, bill, bill.DueDate, billSplits, cancellationToken);
                if (pending is { } p)
                {
                    pendingExpenseSplits.Add(p);
                }
            }

            series.AutoPaidThrough = today;
        }

        // The next bill copies the most recent one. With none left there is
        // nothing to copy, so the series has ended.
        var latest = bills.MaxBy(b => b.DueDate);
        if (latest is null)
        {
            series.Stopped = true;
            return;
        }

        var latestSplits = splitsByBillId.GetValueOrDefault(latest.Id) ?? new List<string>();
        var taken = bills.Select(b => b.DueDate.Date).ToHashSet();

        foreach (var date in series.Schedule().DatesToCreate(series.LastDueDate, series.AnchorDay, today))
        {
            series.LastDueDate = date;

            // A bill you moved onto this date already stands for it.
            if (!taken.Add(date))
            {
                continue;
            }

            // A date that has already come, in a series that pays itself,
            // is one the bank paid on that day.
            var isPaid = series.PaysItself && date <= today;
            var bill = new Bill
            {
                SpaceId = series.SpaceId,
                Series = series,
                PayeeName = latest.PayeeName,
                PaymentDue = latest.PaymentDue,
                Category = latest.Category,
                IsCardPayment = latest.IsCardPayment,
                ChargedToCard = latest.ChargedToCard,
                DueDate = date,
                Paid = isPaid,
                PaidByUserId = isPaid ? series.PaidByUserId : null,
            };

            db.Bills.Add(bill);
            if (latestSplits.Count > 0)
            {
                pendingBillSplits.Add((bill, latestSplits));
            }

            // Records the spending of a bill made paid, dated on its due date.
            var pending = await BillSpending.ReconcileAsync(db, bill, date, latestSplits, cancellationToken);
            if (pending is { } p)
            {
                pendingExpenseSplits.Add(p);
            }
        }
    }
}

using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>An unpaid bill a row could pay.</summary>
/// <param name="SpaceName">The shared space the bill lives in, or null for Personal.</param>
public sealed record BillCandidate(
    long Id,
    string Payee,
    DateTime DueDate,
    decimal Amount,
    bool IsCardPayment,
    int Version,
    string? SpaceName = null);

/// <summary>An expense no bank row points at yet, which a row could join.</summary>
/// <param name="BillChargedToCard">The expense was made by paying a bill, and
/// that bill is already charged to a card.</param>
/// <param name="SpaceName">The shared space the expense lives in, or null for Personal.</param>
public sealed record ExpenseCandidate(
    long Id,
    string Merchant,
    DateTime Date,
    decimal Total,
    bool Paid,
    long? BillId,
    bool BillChargedToCard,
    int Version,
    string? SpaceName = null);

/// <summary>What a row's key has taught: a store name (only from a row an
/// import added) and a category.</summary>
public sealed record Learned(string? StoreName, SpendingCategory Category);

/// <summary>A row an import added, with the name and category its expense has now.</summary>
public sealed record AddedHistory(string Key, string Merchant, SpendingCategory Category);

/// <summary>An expense's name and category.</summary>
public sealed record ExpenseHistory(string Merchant, SpendingCategory Category);

public sealed record SortedRows(IReadOnlyList<ImportRowDto> Rows, int AlreadyImported);

/// <summary>
/// Sorts a file's rows into New, Already recorded and Left out. Each row is
/// checked in this order, and the first rule that fits decides:
/// <list type="number">
/// <item>already imported: its fingerprint is stored for this account;</item>
/// <item>money in: on chequing, left out; on a card, a payment onto the card is
/// left out and anything else is a refund, which may still join a refund you
/// recorded (rule 4);</item>
/// <item>pays an unpaid bill of the same amount due within 7 days;</item>
/// <item>matches an expense of the same total dated from 4 days before to
/// 1 day after;</item>
/// <item>chequing money out left out by its words: transfers, card payments,
/// cash withdrawals;</item>
/// <item>new.</item>
/// </list>
/// A bill or expense is matched by one row of a file at most, the first.
/// </summary>
public static class ImportSorting
{
    public const int BillWindowDays = 7;

    public const int ExpenseDaysBefore = 4;

    public const int ExpenseDaysAfter = 1;

    /// <summary>Money in on a card that is a payment onto it.</summary>
    private static readonly string[] CardPaymentInWords = { "PAYMENT", "PAIEMENT", "THANK YOU", "MERCI" };

    private static readonly string[] TransferWords = { "TRANSFER", "TFR", "VIREMENT" };

    private static readonly string[] CardBrands = { "VISA", "MASTERCARD", "AMEX", "AMERICAN EXPRESS" };

    private static readonly string[] PaymentWords = { "PAYMENT", "PMT", "PAIEMENT" };

    private static readonly string[] CashWords = { "ATM", "WITHDRAWAL", "RETRAIT" };

    public static SortedRows Sort(
        AccountKind kind,
        IReadOnlyList<BankFileRow> rows,
        IReadOnlySet<string> storedFingerprints,
        IReadOnlyList<BillCandidate> bills,
        IReadOnlyList<ExpenseCandidate> expenses,
        IReadOnlyDictionary<string, Learned> learned)
    {
        var sorted = new List<ImportRowDto>();
        var alreadyImported = 0;
        var claimedBills = new HashSet<long>();
        var claimedExpenses = new HashSet<long>();

        foreach (var row in rows)
        {
            if (storedFingerprints.Contains(ImportText.Fingerprint(row.Date, row.Amount, row.Description, row.Occurrence)))
            {
                alreadyImported++;
                continue;
            }

            var dto = NewRow(kind, row, learned);
            Place(kind, row, dto, bills, expenses, claimedBills, claimedExpenses);
            sorted.Add(dto);
        }

        return new SortedRows(sorted, alreadyImported);
    }

    /// <summary>
    /// What each key has taught, for the keys asked for:
    /// <list type="bullet">
    /// <item>the newest row an import added with that key: its expense's name
    /// and category as they are now;</item>
    /// <item>otherwise the newest expense whose store name has that key: its
    /// category.</item>
    /// </list>
    /// Both lists come newest first. A key with nothing to learn is absent.
    /// </summary>
    public static Dictionary<string, Learned> Learn(
        IEnumerable<string> keys,
        IReadOnlyList<AddedHistory> added,
        IReadOnlyList<ExpenseHistory> recorded)
    {
        var wanted = keys.Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        var learned = new Dictionary<string, Learned>(StringComparer.Ordinal);

        foreach (var row in added)
        {
            if (wanted.Contains(row.Key))
            {
                learned.TryAdd(row.Key, new Learned(row.Merchant, row.Category));
            }
        }

        foreach (var expense in recorded)
        {
            var key = ImportText.Key(expense.Merchant);

            if (wanted.Contains(key))
            {
                learned.TryAdd(key, new Learned(null, expense.Category));
            }
        }

        return learned;
    }

    /// <summary>Why chequing money out is not spending, or null when it is.
    /// "BILL PAYMENT ROGERS" is spending; a bill payment names no card brand.</summary>
    public static string? LeftOutReason(IReadOnlyList<string> words)
    {
        if (ImportText.HasAny(words, TransferWords))
        {
            return ImportReasons.Transfer;
        }

        if (ImportText.HasAny(words, CardBrands) && ImportText.HasAny(words, PaymentWords))
        {
            return ImportReasons.CardPayment;
        }

        return ImportText.HasAny(words, CashWords) ? ImportReasons.CashWithdrawal : null;
    }

    /// <summary>A New row: added, with the learned or cleaned store name. Every
    /// row carries these, so one moved to New in the preview has them too.</summary>
    private static ImportRowDto NewRow(AccountKind kind, BankFileRow row, IReadOnlyDictionary<string, Learned> learned)
    {
        var known = learned.GetValueOrDefault(ImportText.Key(row.Description));

        return new ImportRowDto
        {
            Line = row.Line,
            Date = row.Date,
            Amount = row.Amount,
            Description = row.Description,
            Occurrence = row.Occurrence,
            Group = ImportGroup.New,
            Decision = ImportDecision.Add,
            StoreName = known?.StoreName ?? ImportText.StoreName(row.Description),
            Category = known?.Category ?? SpendingCategory.Other,

            // Chequing money has left the account; a card's is owed until the
            // card is paid off. Refunds the same way.
            Paid = kind == AccountKind.Chequing,
        };
    }

    private static void Place(
        AccountKind kind,
        BankFileRow row,
        ImportRowDto dto,
        IReadOnlyList<BillCandidate> bills,
        IReadOnlyList<ExpenseCandidate> expenses,
        HashSet<long> claimedBills,
        HashSet<long> claimedExpenses)
    {
        var words = ImportText.Words(row.Description);

        if (row.Amount < 0)
        {
            if (kind == AccountKind.Chequing)
            {
                LeaveOut(dto, ImportReasons.MoneyIn);
            }
            else if (ImportText.HasAny(words, CardPaymentInWords))
            {
                LeaveOut(dto, ImportReasons.CardPayment);
            }
            else if (!TryJoin(kind, row, dto, expenses, claimedExpenses))
            {
                dto.Reason = ImportReasons.Refund;
            }

            return;
        }

        if (TryPayBill(kind, row, dto, bills, claimedBills) || TryJoin(kind, row, dto, expenses, claimedExpenses))
        {
            return;
        }

        if (kind == AccountKind.Chequing && LeftOutReason(words) is { } reason)
        {
            LeaveOut(dto, reason);
        }
    }

    private static void LeaveOut(ImportRowDto dto, string reason)
    {
        dto.Group = ImportGroup.LeftOut;
        dto.Decision = ImportDecision.Skip;
        dto.Reason = reason;
    }

    private static bool TryPayBill(
        AccountKind kind,
        BankFileRow row,
        ImportRowDto dto,
        IReadOnlyList<BillCandidate> bills,
        HashSet<long> claimed)
    {
        var bill = bills
            .Where(b => !claimed.Contains(b.Id)
                && b.Amount == row.Amount
                && Math.Abs((b.DueDate - row.Date).TotalDays) <= BillWindowDays)
            .OrderBy(b => Math.Abs((b.DueDate - row.Date).TotalDays))
            .ThenByDescending(b => ImportText.SharesWord(b.Payee, row.Description))
            .ThenBy(b => b.Id)
            .FirstOrDefault();

        if (bill is null)
        {
            return false;
        }

        claimed.Add(bill.Id);

        dto.Group = ImportGroup.Recorded;
        dto.Decision = ImportDecision.PayBill;
        dto.BillId = bill.Id;
        dto.MatchVersion = bill.Version;
        dto.SpaceName = bill.SpaceName;

        var payee = bill.SpaceName is { Length: > 0 } spaceName ? $"{bill.Payee} · {spaceName}" : bill.Payee;
        dto.Reason = string.Create(CultureInfo.InvariantCulture, $"pays {payee} (due {bill.DueDate:MMM d})")
            + (kind == AccountKind.CreditCard && !bill.IsCardPayment ? " · charged to a card" : string.Empty);

        return true;
    }

    private static bool TryJoin(
        AccountKind kind,
        BankFileRow row,
        ImportRowDto dto,
        IReadOnlyList<ExpenseCandidate> expenses,
        HashSet<long> claimed)
    {
        var from = row.Date.AddDays(-ExpenseDaysBefore);
        var to = row.Date.AddDays(ExpenseDaysAfter);

        var expense = expenses
            .Where(e => !claimed.Contains(e.Id) && e.Total == row.Amount && e.Date >= from && e.Date <= to)
            .OrderByDescending(e => ImportText.SharesWord(e.Merchant, row.Description))
            .ThenBy(e => Math.Abs((e.Date - row.Date).TotalDays))
            .ThenBy(e => e.Id)
            .FirstOrDefault();

        if (expense is null)
        {
            return false;
        }

        claimed.Add(expense.Id);

        dto.Group = ImportGroup.Recorded;
        dto.Decision = ImportDecision.Join;
        dto.ExpenseId = expense.Id;
        dto.MatchVersion = expense.Version;
        dto.SpaceName = expense.SpaceName;
        dto.Reason = JoinReason(kind, expense);

        return true;
    }

    /// <summary>From a card, a charge recorded as paid is really on credit:
    /// joining turns it pending, or, when a bill made it, charges the bill to
    /// the card.</summary>
    private static string JoinReason(AccountKind kind, ExpenseCandidate expense)
    {
        var reason = expense.SpaceName is { Length: > 0 } spaceName
            ? $"joined to {expense.Merchant} · {spaceName}"
            : $"joined to {expense.Merchant}";

        if (kind != AccountKind.CreditCard || !expense.Paid)
        {
            return reason;
        }

        if (expense.BillId is null)
        {
            return reason + " · becomes pending";
        }

        return expense.BillChargedToCard ? reason : reason + " · bill becomes charged to a card";
    }
}

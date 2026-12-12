using System.Globalization;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The sorting rules, in the spec's order: already imported, money in, pays a
/// bill, matches something recorded, left out by its words, new.
/// </summary>
public sealed class ImportSortingTests
{
    private static DateTime D(int month, int day) => new(2026, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static BankFileRow Row(decimal amount, string description, DateTime? date = null, int line = 2, int occurrence = 1) =>
        new(line, date ?? D(12, 10), amount, description, occurrence);

    private static BillCandidate Bill(
        long id, string payee, DateTime due, decimal amount = 85m, bool isCardPayment = false, int version = 1,
        string? spaceName = null) =>
        new(id, payee, due, amount, isCardPayment, version, spaceName);

    private static ExpenseCandidate Expense(
        long id, string merchant, DateTime date, decimal total = 4.35m, bool paid = true,
        long? billId = null, bool billChargedToCard = false, int version = 1, string? spaceName = null) =>
        new(id, merchant, date, total, paid, billId, billChargedToCard, version, spaceName);

    private static SortedRows Sort(
        AccountKind kind,
        IEnumerable<BankFileRow> rows,
        IEnumerable<BillCandidate>? bills = null,
        IEnumerable<ExpenseCandidate>? expenses = null,
        IEnumerable<string>? stored = null,
        IReadOnlyDictionary<string, Learned>? learned = null) =>
        ImportSorting.Sort(
            kind,
            rows.ToList(),
            (stored ?? Enumerable.Empty<string>()).ToHashSet(),
            (bills ?? Enumerable.Empty<BillCandidate>()).ToList(),
            (expenses ?? Enumerable.Empty<ExpenseCandidate>()).ToList(),
            learned ?? new Dictionary<string, Learned>());

    private static ImportRowDto One(
        AccountKind kind,
        BankFileRow row,
        IEnumerable<BillCandidate>? bills = null,
        IEnumerable<ExpenseCandidate>? expenses = null,
        IReadOnlyDictionary<string, Learned>? learned = null) =>
        Assert.Single(Sort(kind, new[] { row }, bills, expenses, learned: learned).Rows);

    private static string Print(BankFileRow row) =>
        ImportText.Fingerprint(row.Date, row.Amount, row.Description, row.Occurrence);

    [Fact]
    public void A_row_already_imported_is_counted_and_not_listed()
    {
        var row = Row(84.12m, "LOBLAWS 1029 TORONTO ON");

        var sorted = Sort(AccountKind.Chequing, new[] { row }, stored: new[] { Print(row) });

        Assert.Empty(sorted.Rows);
        Assert.Equal(1, sorted.AlreadyImported);
    }

    [Fact]
    public void The_second_of_two_identical_rows_is_new_when_only_the_first_was_imported()
    {
        var first = Row(4.35m, "TIM HORTONS #1234", line: 2, occurrence: 1);
        var second = Row(4.35m, "TIM HORTONS #1234", line: 3, occurrence: 2);

        var sorted = Sort(AccountKind.Chequing, new[] { first, second }, stored: new[] { Print(first) });

        Assert.Equal(3, Assert.Single(sorted.Rows).Line);
        Assert.Equal(1, sorted.AlreadyImported);
    }

    [Fact]
    public void A_new_purchase_from_chequing_is_added_paid_with_its_cleaned_name()
    {
        var row = One(AccountKind.Chequing, Row(84.12m, "LOBLAWS 1029 TORONTO ON", line: 7));

        Assert.Equal(7, row.Line);
        Assert.Equal(D(12, 10), row.Date);
        Assert.Equal(84.12m, row.Amount);
        Assert.Equal("LOBLAWS 1029 TORONTO ON", row.Description);
        Assert.Equal(1, row.Occurrence);
        Assert.Equal(ImportGroup.New, row.Group);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(string.Empty, row.Reason);
        Assert.Equal("Loblaws Toronto", row.StoreName);
        Assert.Equal(SpendingCategory.Other, row.Category);
        Assert.True(row.Paid);
        Assert.Null(row.ExpenseId);
        Assert.Null(row.BillId);
        Assert.Null(row.MatchVersion);
    }

    [Fact]
    public void A_card_purchase_arrives_pending() =>
        Assert.False(One(AccountKind.CreditCard, Row(84.12m, "LOBLAWS 1029 TORONTO ON")).Paid);

    [Fact]
    public void Money_in_on_chequing_is_left_out()
    {
        var row = One(AccountKind.Chequing, Row(-2150m, "PAYROLL DEPOSIT MAPLE CORP"));

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal(ImportDecision.Skip, row.Decision);
        Assert.Equal(ImportReasons.MoneyIn, row.Reason);
    }

    [Theory]
    [InlineData("PAYMENT - THANK YOU")]
    [InlineData("PAYMENT RECEIVED")]
    [InlineData("PAIEMENT MERCI")]
    [InlineData("Paiement reçu - merci")]
    public void A_payment_onto_a_card_is_left_out(string description)
    {
        var row = One(AccountKind.CreditCard, Row(-500m, description));

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal(ImportReasons.CardPayment, row.Reason);
    }

    [Fact]
    public void Other_money_in_on_a_card_is_a_new_refund()
    {
        var row = One(AccountKind.CreditCard, Row(-42.99m, "AMAZON.CA*AB12C3"));

        Assert.Equal(ImportGroup.New, row.Group);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(ImportReasons.Refund, row.Reason);
        Assert.False(row.Paid);
    }

    [Fact]
    public void A_card_refund_joins_a_refund_you_recorded()
    {
        var row = One(
            AccountKind.CreditCard,
            Row(-42.99m, "AMAZON.CA*AB12C3"),
            expenses: new[] { Expense(5, "Amazon", D(12, 9), total: -42.99m, paid: false) });

        Assert.Equal(ImportGroup.Recorded, row.Group);
        Assert.Equal(ImportDecision.Join, row.Decision);
        Assert.Equal(5, row.ExpenseId);
        Assert.Equal("joined to Amazon", row.Reason);
    }

    [Fact]
    public void Money_in_on_a_card_never_pays_a_bill()
    {
        var row = One(AccountKind.CreditCard, Row(-85m, "ROGERS CREDIT"), bills: new[] { Bill(1, "Rogers", D(12, 10), amount: -85m) });

        Assert.Equal(ImportReasons.Refund, row.Reason);
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(-7, true)]
    [InlineData(8, false)]
    [InlineData(-8, false)]
    public void A_row_pays_an_unpaid_bill_due_within_7_days(int dueOffset, bool pays)
    {
        var row = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT ROGERS", D(12, 10)),
            bills: new[] { Bill(3, "Rogers", D(12, 10).AddDays(dueOffset), version: 4) });

        if (pays)
        {
            Assert.Equal(ImportGroup.Recorded, row.Group);
            Assert.Equal(ImportDecision.PayBill, row.Decision);
            Assert.Equal(3, row.BillId);
            Assert.Equal(4, row.MatchVersion);
            Assert.Equal(
                string.Create(CultureInfo.InvariantCulture, $"pays Rogers (due {D(12, 10).AddDays(dueOffset):MMM d})"),
                row.Reason);
        }
        else
        {
            Assert.Equal(ImportGroup.New, row.Group);
            Assert.Null(row.BillId);
        }
    }

    [Fact]
    public void A_bill_of_another_amount_is_not_paid() =>
        Assert.Equal(
            ImportGroup.New,
            One(AccountKind.Chequing, Row(85m, "BILL PAYMENT ROGERS"), bills: new[] { Bill(3, "Rogers", D(12, 10), amount: 85.01m) }).Group);

    [Fact]
    public void A_bill_paid_from_a_card_says_it_is_charged_to_a_card()
    {
        var row = One(AccountKind.CreditCard, Row(16.99m, "NETFLIX.COM"), bills: new[] { Bill(3, "Netflix", D(12, 14), amount: 16.99m) });

        Assert.Equal("pays Netflix (due Dec 14) · charged to a card", row.Reason);
    }

    [Fact]
    public void A_card_payment_bill_is_never_charged_to_a_card()
    {
        var row = One(
            AccountKind.CreditCard,
            Row(500m, "TD VISA PAYMENT"),
            bills: new[] { Bill(3, "TD Visa", D(12, 14), amount: 500m, isCardPayment: true) });

        Assert.Equal("pays TD Visa (due Dec 14)", row.Reason);
    }

    [Fact]
    public void A_card_payment_from_chequing_finds_its_card_payment_bill_before_the_word_rules()
    {
        var row = One(
            AccountKind.Chequing,
            Row(500m, "TD VISA PAYMENT"),
            bills: new[] { Bill(3, "TD Visa", D(12, 14), amount: 500m, isCardPayment: true) });

        Assert.Equal(ImportDecision.PayBill, row.Decision);
        Assert.Equal("pays TD Visa (due Dec 14)", row.Reason);
    }

    [Fact]
    public void Of_several_bills_the_nearest_due_date_wins()
    {
        var row = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT", D(12, 10)),
            bills: new[] { Bill(1, "Rogers", D(12, 14)), Bill(2, "Bell", D(12, 8)) });

        Assert.Equal(2, row.BillId);
    }

    [Fact]
    public void Of_bills_due_as_near_a_shared_word_wins_then_the_lowest_id()
    {
        var bySharedWord = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT ROGERS", D(12, 10)),
            bills: new[] { Bill(1, "Bell", D(12, 12)), Bill(2, "Rogers", D(12, 8)) });

        var byId = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT", D(12, 10)),
            bills: new[] { Bill(9, "Bell", D(12, 12)), Bill(4, "Rogers", D(12, 8)) });

        Assert.Equal(2, bySharedWord.BillId);
        Assert.Equal(4, byId.BillId);
    }

    [Fact]
    public void A_bill_is_paid_by_one_row_of_a_file_only()
    {
        var sorted = Sort(
            AccountKind.Chequing,
            new[] { Row(85m, "BILL PAYMENT ROGERS", line: 2), Row(85m, "BILL PAYMENT ROGERS", line: 3, occurrence: 2) },
            bills: new[] { Bill(1, "Rogers", D(12, 10)) });

        Assert.Equal(ImportDecision.PayBill, sorted.Rows[0].Decision);
        Assert.Equal(ImportDecision.Add, sorted.Rows[1].Decision);
    }

    [Fact]
    public void A_bill_comes_before_an_expense_of_the_same_amount()
    {
        var row = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT ROGERS"),
            bills: new[] { Bill(1, "Rogers", D(12, 10)) },
            expenses: new[] { Expense(7, "Rogers", D(12, 10), total: 85m) });

        Assert.Equal(ImportDecision.PayBill, row.Decision);
    }

    [Theory]
    [InlineData(-4, true)]
    [InlineData(-5, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void An_expense_joins_from_4_days_before_the_row_to_1_day_after(int expenseOffset, bool joins)
    {
        var row = One(
            AccountKind.Chequing,
            Row(4.35m, "TIM HORTONS #1234", D(12, 10)),
            expenses: new[] { Expense(7, "Tim Hortons", D(12, 10).AddDays(expenseOffset), version: 3) });

        if (joins)
        {
            Assert.Equal(ImportGroup.Recorded, row.Group);
            Assert.Equal(ImportDecision.Join, row.Decision);
            Assert.Equal(7, row.ExpenseId);
            Assert.Equal(3, row.MatchVersion);
            Assert.Equal("joined to Tim Hortons", row.Reason);
        }
        else
        {
            Assert.Equal(ImportGroup.New, row.Group);
        }
    }

    [Fact]
    public void Of_several_expenses_a_shared_word_wins_over_a_nearer_date()
    {
        var row = One(
            AccountKind.Chequing,
            Row(4.35m, "TIM HORTONS #1234", D(12, 10)),
            expenses: new[] { Expense(1, "Corner Store", D(12, 10)), Expense(2, "Tim Hortons", D(12, 7)) });

        Assert.Equal(2, row.ExpenseId);
    }

    [Fact]
    public void Of_expenses_with_no_shared_word_the_nearest_date_wins_then_the_lowest_id()
    {
        var byDate = One(
            AccountKind.Chequing,
            Row(4.35m, "SQ *CAFE", D(12, 10)),
            expenses: new[] { Expense(1, "Corner Store", D(12, 7)), Expense(2, "Bakery", D(12, 9)) });

        var byId = One(
            AccountKind.Chequing,
            Row(4.35m, "SQ *CAFE", D(12, 10)),
            expenses: new[] { Expense(8, "Corner Store", D(12, 9)), Expense(3, "Bakery", D(12, 9)) });

        Assert.Equal(2, byDate.ExpenseId);
        Assert.Equal(3, byId.ExpenseId);
    }

    [Fact]
    public void An_expense_is_joined_by_one_row_of_a_file_only()
    {
        var sorted = Sort(
            AccountKind.Chequing,
            new[] { Row(4.35m, "TIM HORTONS", line: 2), Row(4.35m, "TIM HORTONS", line: 3, occurrence: 2) },
            expenses: new[] { Expense(7, "Tim Hortons", D(12, 10)) });

        Assert.Equal(ImportDecision.Join, sorted.Rows[0].Decision);
        Assert.Equal(ImportDecision.Add, sorted.Rows[1].Decision);
    }

    [Theory]
    [InlineData(AccountKind.CreditCard, true, null, false, "joined to Tim Hortons · becomes pending")]
    [InlineData(AccountKind.CreditCard, false, null, false, "joined to Tim Hortons")]
    [InlineData(AccountKind.CreditCard, true, 4L, false, "joined to Tim Hortons · bill becomes charged to a card")]
    [InlineData(AccountKind.CreditCard, true, 4L, true, "joined to Tim Hortons")]
    [InlineData(AccountKind.Chequing, true, null, false, "joined to Tim Hortons")]
    [InlineData(AccountKind.Chequing, true, 4L, false, "joined to Tim Hortons")]
    public void A_join_says_what_it_will_change(AccountKind kind, bool paid, long? billId, bool charged, string reason)
    {
        var row = One(
            kind,
            Row(4.35m, "TIM HORTONS"),
            expenses: new[] { Expense(7, "Tim Hortons", D(12, 10), paid: paid, billId: billId, billChargedToCard: charged) });

        Assert.Equal(reason, row.Reason);
    }

    [Theory]
    [InlineData("TRANSFER TO SAVINGS", ImportReasons.Transfer)]
    [InlineData("E-TRANSFER SENT J SMITH", ImportReasons.Transfer)]
    [InlineData("TFR-TO 1234567", ImportReasons.Transfer)]
    [InlineData("VIREMENT ENVOYÉ", ImportReasons.Transfer)]
    [InlineData("TD VISA PAYMENT", ImportReasons.CardPayment)]
    [InlineData("PMT MASTERCARD", ImportReasons.CardPayment)]
    [InlineData("AMERICAN EXPRESS PAIEMENT", ImportReasons.CardPayment)]
    [InlineData("ATM WITHDRAWAL", ImportReasons.CashWithdrawal)]
    [InlineData("RETRAIT GAB", ImportReasons.CashWithdrawal)]
    public void Chequing_money_out_is_left_out_by_its_words(string description, string reason)
    {
        var row = One(AccountKind.Chequing, Row(100m, description));

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal(ImportDecision.Skip, row.Decision);
        Assert.Equal(reason, row.Reason);
    }

    [Theory]
    [InlineData("BILL PAYMENT ROGERS")]
    [InlineData("VISA DEBIT PURCHASE BOOKSHOP")]
    [InlineData("TRANSFERRED GOODS INC")]
    public void Bill_payments_and_lone_card_brands_stay_spending(string description) =>
        Assert.Equal(ImportGroup.New, One(AccountKind.Chequing, Row(100m, description)).Group);

    [Fact]
    public void The_word_rules_are_for_chequing_only() =>
        Assert.Equal(ImportGroup.New, One(AccountKind.CreditCard, Row(2.50m, "TRANSFER FEE")).Group);

    [Fact]
    public void A_matched_row_is_not_left_out_by_its_words()
    {
        var row = One(
            AccountKind.Chequing,
            Row(500m, "TRANSFER TO LANDLORD"),
            expenses: new[] { Expense(7, "Rent", D(12, 10), total: 500m) });

        Assert.Equal(ImportDecision.Join, row.Decision);
    }

    [Fact]
    public void A_learned_store_name_and_category_are_used()
    {
        var learned = new Dictionary<string, Learned> { ["TIM HORTONS"] = new("Tim Hortons", SpendingCategory.Dining) };

        var row = One(AccountKind.Chequing, Row(4.35m, "TIM HORTONS #1234 TORONTO ON"), learned: learned);

        Assert.Equal("Tim Hortons", row.StoreName);
        Assert.Equal(SpendingCategory.Dining, row.Category);
    }

    [Fact]
    public void A_learned_category_alone_keeps_the_cleaned_name()
    {
        var learned = new Dictionary<string, Learned> { ["TIM HORTONS"] = new(null, SpendingCategory.Dining) };

        var row = One(AccountKind.Chequing, Row(4.35m, "TIM HORTONS #1234 TORONTO ON"), learned: learned);

        Assert.Equal("Tim Hortons Toronto", row.StoreName);
        Assert.Equal(SpendingCategory.Dining, row.Category);
    }

    [Fact]
    public void Left_out_and_recorded_rows_carry_a_name_and_category_for_moving_to_new()
    {
        var learned = new Dictionary<string, Learned> { ["PAYROLL DEPOSIT"] = new("Payroll", SpendingCategory.Other) };

        var row = One(AccountKind.Chequing, Row(-2150m, "PAYROLL DEPOSIT MAPLE CORP"), learned: learned);

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal("Payroll", row.StoreName);
        Assert.True(row.Paid);
    }

    [Fact]
    public void Rows_keep_the_files_order()
    {
        var sorted = Sort(
            AccountKind.Chequing,
            new[] { Row(-2150m, "PAYROLL", line: 2), Row(84.12m, "LOBLAWS", line: 3), Row(500m, "TRANSFER", line: 4) });

        Assert.Equal(new[] { 2, 3, 4 }, sorted.Rows.Select(r => r.Line));
    }

    [Fact]
    public void Learning_prefers_the_newest_row_added_by_an_import()
    {
        var learned = ImportSorting.Learn(
            new[] { "TIM HORTONS" },
            new[]
            {
                new AddedHistory("TIM HORTONS", "Tim's", SpendingCategory.Dining),
                new AddedHistory("TIM HORTONS", "Tim Hortons old", SpendingCategory.Groceries),
            },
            new[] { new ExpenseHistory("Tim Hortons", SpendingCategory.Shopping) });

        Assert.Equal(new Learned("Tim's", SpendingCategory.Dining), learned["TIM HORTONS"]);
    }

    [Fact]
    public void Without_an_imported_row_learning_takes_the_newest_expense_category()
    {
        var learned = ImportSorting.Learn(
            new[] { "TIM HORTONS" },
            Array.Empty<AddedHistory>(),
            new[]
            {
                new ExpenseHistory("Tim Hortons", SpendingCategory.Dining),
                new ExpenseHistory("Tim Hortons", SpendingCategory.Groceries),
            });

        Assert.Equal(new Learned(null, SpendingCategory.Dining), learned["TIM HORTONS"]);
    }

    [Fact]
    public void Learning_ignores_keys_not_asked_for_and_empty_keys()
    {
        var learned = ImportSorting.Learn(
            new[] { "LOBLAWS TORONTO", string.Empty },
            new[] { new AddedHistory("TIM HORTONS", "Tim Hortons", SpendingCategory.Dining) },
            new[] { new ExpenseHistory("12345", SpendingCategory.Dining) });

        Assert.Empty(learned);
    }

    [Fact]
    public void Shared_space_join_and_pay_bill_reasons_include_space_name_while_Personal_omits_it()
    {
        var personalJoin = One(
            AccountKind.Chequing,
            Row(4.35m, "TIM HORTONS"),
            expenses: new[] { Expense(1, "Tim Hortons", D(12, 10)) });

        Assert.Null(personalJoin.SpaceName);
        Assert.Equal("joined to Tim Hortons", personalJoin.Reason);

        var sharedJoin = One(
            AccountKind.Chequing,
            Row(4.35m, "TIM HORTONS"),
            expenses: new[] { Expense(2, "Tim Hortons", D(12, 10), spaceName: "Home") });

        Assert.Equal("Home", sharedJoin.SpaceName);
        Assert.Equal("joined to Tim Hortons · Home", sharedJoin.Reason);

        var sharedCardPending = One(
            AccountKind.CreditCard,
            Row(4.35m, "TIM HORTONS"),
            expenses: new[] { Expense(3, "Tim Hortons", D(12, 10), paid: true, spaceName: "Home") });

        Assert.Equal("Home", sharedCardPending.SpaceName);
        Assert.Equal("joined to Tim Hortons · Home · becomes pending", sharedCardPending.Reason);

        var sharedCardBill = One(
            AccountKind.CreditCard,
            Row(85m, "ROGERS"),
            expenses: new[] { Expense(4, "Rogers", D(12, 10), total: 85m, paid: true, billId: 9, billChargedToCard: false, spaceName: "Home") });

        Assert.Equal("Home", sharedCardBill.SpaceName);
        Assert.Equal("joined to Rogers · Home · bill becomes charged to a card", sharedCardBill.Reason);

        var personalPayBill = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT ROGERS"),
            bills: new[] { Bill(5, "Rogers", D(12, 14), amount: 85m) });

        Assert.Null(personalPayBill.SpaceName);
        Assert.Equal("pays Rogers (due Dec 14)", personalPayBill.Reason);

        var sharedPayBill = One(
            AccountKind.Chequing,
            Row(120m, "BILL PAYMENT HYDRO"),
            bills: new[] { Bill(6, "Hydro", D(12, 14), amount: 120m, spaceName: "Home") });

        Assert.Equal("Home", sharedPayBill.SpaceName);
        Assert.Equal("pays Hydro · Home (due Dec 14)", sharedPayBill.Reason);

        var sharedCardPayBill = One(
            AccountKind.CreditCard,
            Row(16.99m, "NETFLIX.COM"),
            bills: new[] { Bill(7, "Netflix", D(12, 14), amount: 16.99m, spaceName: "Cottage") });

        Assert.Equal("Cottage", sharedCardPayBill.SpaceName);
        Assert.Equal("pays Netflix · Cottage (due Dec 14) · charged to a card", sharedCardPayBill.Reason);
    }
}

namespace BillsMinimalApi.Contracts;

/// <summary>What kind of account a bank file comes from. Chequing rows arrive
/// paid; credit card rows arrive pending until the card is paid off.</summary>
public enum AccountKind
{
    Chequing = 0,
    CreditCard = 1,
}

/// <summary>What became of a bank row that was imported.</summary>
public enum BankRowOutcome
{
    Added = 0,
    Joined = 1,
    PaidBill = 2,
    Skipped = 3,
}

/// <summary>The preview's three groups.</summary>
public enum ImportGroup
{
    New = 0,
    Recorded = 1,
    LeftOut = 2,
}

/// <summary>What Import does with one row.</summary>
public enum ImportDecision
{
    Add = 0,
    Join = 1,
    PayBill = 2,
    Skip = 3,
}

/// <summary>How a numeric date in which day and month could swap is read.
/// Year-first dates are always year/month/day.</summary>
public enum DateOrder
{
    MonthDayYear = 0,
    DayMonthYear = 1,
    YearMonthDay = 2,
}

/// <summary>What a column of the file holds, as the confirm step offers it.</summary>
public enum ColumnRole
{
    Ignore = 0,
    Date = 1,
    Description = 2,
    Amount = 3,
    MoneyOut = 4,
    MoneyIn = 5,
}

/// <summary>The words the import sheet shows for these choices.</summary>
public static class ImportNames
{
    /// <summary>The confirm step's role choices, in the order offered.</summary>
    public static IReadOnlyList<ColumnRole> Roles { get; } = new[]
    {
        ColumnRole.Date,
        ColumnRole.Description,
        ColumnRole.Amount,
        ColumnRole.MoneyOut,
        ColumnRole.MoneyIn,
        ColumnRole.Ignore,
    };

    public static IReadOnlyList<DateOrder> Orders { get; } = new[]
    {
        DateOrder.MonthDayYear,
        DateOrder.DayMonthYear,
        DateOrder.YearMonthDay,
    };

    public static string DisplayName(this AccountKind kind) =>
        kind == AccountKind.CreditCard ? "Credit card" : "Chequing";

    public static string DisplayName(this ColumnRole role) => role switch
    {
        ColumnRole.Date => "Date",
        ColumnRole.Description => "Description",
        ColumnRole.Amount => "Amount",
        ColumnRole.MoneyOut => "Money out",
        ColumnRole.MoneyIn => "Money in",
        _ => "Ignore",
    };

    public static string DisplayName(this DateOrder order) => order switch
    {
        DateOrder.DayMonthYear => "day/month/year",
        DateOrder.YearMonthDay => "year/month/day",
        _ => "month/day/year",
    };
}

/// <summary>The preview's fixed reasons. The others name a store or a bill
/// and are written where they are found.</summary>
public static class ImportReasons
{
    public const string Refund = "refund";

    public const string CardPayment = "card payment";

    public const string MoneyIn = "money in";

    public const string Transfer = "transfer";

    public const string CashWithdrawal = "cash withdrawal";
}
